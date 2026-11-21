// =============================================================================
// JidAliasTable
//
// The LID/phone map, and the canonical-address rules that read it.
//
// Extracted from WhatsAppService, where the map was a property and the rules
// were four private methods around it. Keeping them apart was the problem: the
// rules are the only reason the map exists, and every caller that reached for
// the dictionary directly was one reimplementing a rule badly.
//
// The durable home for LID/PN pairs is LidMappingStore (SQLite + memory cache).
// This table stays the synchronous seam for canonicalization (incoming path /
// XAML), reading the store via ILidMappingMemory and dual-writing LID↔PN pairs
// back (phase 3.7b). Self-poisoning and LID-like rules stay here.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Models;

namespace Unison.Core.State
{
    public sealed class JidAliasTable : IDictionary<string, string>, IReadOnlyDictionary<string, string>
    {
        private readonly object _sync = new object();

        // Case-insensitive, like the file this table is loaded from and saved to. It used to be
        // ordinal, which made the two disagree in both directions: two addresses differing only
        // in case were two aliases in memory and one on disk, so one of them vanished on the
        // next start - and Snapshot(), which copies into a case-insensitive dictionary for the
        // persist, throws outright if both are present. That throw runs inside the suspend
        // write, where it would take the chat catalogue down with it.
        private readonly Dictionary<string, string> _inner =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private Func<string> _selfId;
        private Func<string> _selfLid;
        private Func<string> _selfPhone;
        private ILidMappingMemory _lidMemory;
        private int _bulkImportDepth;
        private bool _bulkImportDirty;

        /// <summary>Pairs set inside the open bulk scope; only these are remembered on close.</summary>
        private Dictionary<string, string> _bulkImportPairs;
        private long _changeGeneration;

        /// <summary>
        /// Raised when the map changed, which is what lets caches keyed by canonical address
        /// know they went stale.
        /// </summary>
        /// <remarks>
        /// A plain dictionary with the callers bumping a counter would do the same, and did not:
        /// the map is written from twenty-odd places, and the one that is added next is the one
        /// that forgets. Here there is nowhere to forget it.
        /// </remarks>
        public event EventHandler Changed;

        /// <summary>
        /// Points the table at the logged-in account. Deliberately two functions rather than two
        /// strings: the account's own LID arrives after pairing and is written in place on the
        /// existing auth state, so a snapshot taken here would be a snapshot of null, and the
        /// self-poisoning guards below would quietly stop firing.
        /// </summary>
        /// <param name="selfPhone">The account's phone digits, when known apart from its id. Optional.</param>
        public void BindSelf(Func<string> selfId, Func<string> selfLid, Func<string> selfPhone = null)
        {
            _selfId = selfId;
            _selfLid = selfLid;
            _selfPhone = selfPhone;
        }

        /// <summary>
        /// Optional sync peek / dual-write seam into <c>LidMappingStore</c> (phase 3.7b).
        /// Misses promote into this table; indexer/`Add` remember LID↔PN pairs back into the store.
        /// </summary>
        public void AttachLidMappingMemory(ILidMappingMemory memory)
        {
            _lidMemory = memory;
        }

        /// <summary>
        /// True while a <see cref="BeginBulkImport"/> scope is open (including nested).
        /// Hosts use this to defer per-pair socket dual-writes until the outer flush.
        /// </summary>
        public bool IsBulkImporting
        {
            get
            {
                lock (_sync)
                {
                    return _bulkImportDepth > 0;
                }
            }
        }

        /// <summary>
        /// Coalesces dual-write + <see cref="Changed"/> across many sets (persistence restore).
        /// Dispose flushes one <c>RememberPairs</c> of the pairs set in the scope and one change notify.
        /// </summary>
        public IDisposable BeginBulkImport()
        {
            lock (_sync)
            {
                _bulkImportDepth++;
            }

            return new BulkImportScope(this);
        }

        /// <summary>
        /// The logged-in account's addresses, or null before pairing. Identity only: no name and
        /// no picture, which belong to the profile rather than to the address table.
        /// </summary>
        public Profile Self
        {
            get
            {
                if (!HasSelf)
                {
                    return null;
                }

                return new Profile
                {
                    Id = SelfId,
                    Lid = SelfLid,
                    Phone = _selfPhone == null ? null : _selfPhone()
                };
            }
        }

        // ---------------------------------------------------------------------
        // Canonical address
        // ---------------------------------------------------------------------

        /// <summary>
        /// Bumps on every map mutation that raises <see cref="Changed"/>. Deduper skips a pass
        /// when this matches the generation it already planned against.
        /// </summary>
        public long ChangeGeneration
        {
            get { lock (_sync) { return _changeGeneration; } }
        }

        /// <summary>
        /// The address a contact should be filed under, given everything the session has learned.
        /// Returns the input normalized when nothing is known about it.
        /// </summary>
        public string GetCanonicalJid(string jid) => ResolveCanonical(jid, promoteMisses: true);

        /// <summary>
        /// Same rules as <see cref="GetCanonicalJid"/> but never promotes LidMapping misses into
        /// the table (no <see cref="Changed"/>). Use for bulk planning on a worker thread.
        /// </summary>
        public string PeekCanonicalJid(string jid) => ResolveCanonical(jid, promoteMisses: false);

        private string ResolveCanonical(string jid, bool promoteMisses)
        {
            if (string.IsNullOrEmpty(jid)) return jid;
            // Live business endpoints use @hosted / @hosted.lid; history and the chat list
            // key on the plain servers. Fold before alias lookup so both land on one row.
            string normalized = JidHelper.ToPlainChatServer(jid);

            if (TryResolveAlias(normalized, promoteMisses, out var alias))
            {
                string normalizedAlias = JidHelper.ToPlainChatServer(alias);

                bool isBidirectionalSelfAlias =
                    IsSelfLinked(normalizedAlias) &&
                    TryResolveAlias(normalizedAlias, promoteMisses, out var reverseAlias) &&
                    string.Equals(Normalize(reverseAlias), normalized, StringComparison.OrdinalIgnoreCase);

                // Guard: never canonicalize a non-self contact to our own JID.
                if (!IsSelfLinked(normalized) && IsSelfLinked(normalizedAlias) && !isBidirectionalSelfAlias)
                {
                    Debug.WriteLine($"[JidAliasTable] Ignoring alias that maps contact to self: {normalized} -> {normalizedAlias}");
                    return normalized;
                }

                // Some devices surface LID-like identifiers on @s.whatsapp.net (e.g. 931....1@s.whatsapp.net).
                // If both ends are @s.whatsapp.net, prefer the non-instance form as canonical.
                bool normalizedIsPn = normalized.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase);
                bool aliasIsPn = normalizedAlias.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase);
                if (normalizedIsPn && aliasIsPn)
                {
                    bool normalizedIsLidLike = IsLidLike(normalized);
                    bool aliasIsLidLike = IsLidLike(normalizedAlias);
                    if (normalizedIsLidLike && !aliasIsLidLike) return normalizedAlias;
                    if (!normalizedIsLidLike && aliasIsLidLike) return normalized;
                }

                // Favor @s.whatsapp.net (PN) as the canonical JID if both are available
                if (normalizedAlias.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase) && !IsLidLike(normalizedAlias)) return normalizedAlias;
                if (normalized.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase) && !IsLidLike(normalized)) return normalized;

                return normalizedAlias;
            }

            string lidLikeAlias = GetCanonicalForLidLikeSWhatsappJid(normalized, promoteMisses);
            if (!string.IsNullOrWhiteSpace(lidLikeAlias))
            {
                return lidLikeAlias;
            }

            if (IsSelfLinked(normalized))
            {
                string selfJid = GetCanonicalSelfPnJid();
                if (!string.IsNullOrWhiteSpace(selfJid))
                {
                    return selfJid;
                }
            }

            return normalized;
        }

        /// <summary>
        /// Whether the JID is the logged-in account: directly, through an alias, or as a
        /// device-suffixed PN whose base LID we are known by.
        /// </summary>
        public bool IsSelfLinked(string jid)
        {
            if (string.IsNullOrWhiteSpace(jid) || !HasSelf)
            {
                return false;
            }

            string normalized = Normalize(jid);
            if (IsSelfJid(normalized))
            {
                return true;
            }

            if (TryGetValue(normalized, out var alias) && IsSelfJid(alias))
            {
                return true;
            }

            if (normalized.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase) &&
                normalized.Split('@')[0].Contains("."))
            {
                string user = normalized.Split('@')[0];
                int dotIndex = user.IndexOf('.');
                if (dotIndex > 0)
                {
                    string baseLid = $"{user.Substring(0, dotIndex)}@lid";
                    if (TryGetValue(baseLid, out var baseAlias) && IsSelfJid(baseAlias))
                    {
                        return true;
                    }
                }
            }

            string candidateUser = GetBaseUserPart(normalized);
            if (string.IsNullOrWhiteSpace(candidateUser))
            {
                return false;
            }

            string meIdUser = GetBaseUserPart(Normalize(SelfId));
            string meLidUser = GetBaseUserPart(Normalize(SelfLid));

            return string.Equals(candidateUser, meIdUser, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(candidateUser, meLidUser, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The account itself, without consulting aliases.</summary>
        public bool IsSelfJid(string jid)
        {
            if (string.IsNullOrEmpty(jid) || !HasSelf) return false;

            string normalized = Normalize(jid);
            string meId = Normalize(SelfId);
            string meLid = Normalize(SelfLid);

            return normalized == meId || (!string.IsNullOrEmpty(meLid) && normalized == meLid);
        }

        /// <summary>
        /// A LID, or one of the LID-shaped identifiers some devices surface on @s.whatsapp.net,
        /// which carry an instance suffix after a dot.
        /// </summary>
        public bool IsLidLike(string jid)
        {
            string normalized = JidHelper.ToPlainChatServer(jid);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return false;
            }

            if (normalized.EndsWith("@lid", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!normalized.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string user = normalized.Split('@')[0];
            return user.Contains(".");
        }

        /// <summary>The account's own phone JID, preferred over its LID wherever one is known.</summary>
        public string GetCanonicalSelfPnJid()
        {
            string meId = Normalize(SelfId);
            if (!string.IsNullOrWhiteSpace(meId) &&
                meId.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase) &&
                !IsLidLike(meId))
            {
                return meId;
            }

            string meLid = Normalize(SelfLid);
            if (!string.IsNullOrWhiteSpace(meLid) &&
                TryGetValue(meLid, out var alias))
            {
                string normalizedAlias = Normalize(alias);
                if (!string.IsNullOrWhiteSpace(normalizedAlias) &&
                    normalizedAlias.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase) &&
                    !IsLidLike(normalizedAlias))
                {
                    return normalizedAlias;
                }
            }

            if (!string.IsNullOrWhiteSpace(meId))
            {
                return meId;
            }

            return string.IsNullOrWhiteSpace(meLid) ? null : meLid;
        }

        private string GetCanonicalForLidLikeSWhatsappJid(string normalized, bool promoteMisses)
        {
            if (string.IsNullOrWhiteSpace(normalized) ||
                !normalized.EndsWith("@s.whatsapp.net", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string user = normalized.Split('@')[0];
            int dotIndex = user.IndexOf('.');
            if (dotIndex <= 0)
            {
                return null;
            }

            string baseLid = $"{user.Substring(0, dotIndex)}@lid";
            if (TryResolveAlias(baseLid, promoteMisses, out var alias))
            {
                string canonical = Normalize(alias);
                if (!string.IsNullOrWhiteSpace(canonical))
                {
                    bool isBidirectionalSelfAlias =
                        IsSelfLinked(canonical) &&
                        TryResolveAlias(canonical, promoteMisses, out var reverseAlias) &&
                        string.Equals(Normalize(reverseAlias), baseLid, StringComparison.OrdinalIgnoreCase);

                    if (!IsSelfLinked(baseLid) && IsSelfLinked(canonical) && !isBidirectionalSelfAlias)
                    {
                        Debug.WriteLine($"[JidAliasTable] Ignoring dotted alias that maps contact to self: {normalized} -> {canonical}");
                        return null;
                    }

                    return ResolveCanonical(canonical, promoteMisses);
                }
            }

            if (IsSelfLinked(baseLid))
            {
                return GetCanonicalSelfPnJid();
            }

            return null;
        }

        private static string GetBaseUserPart(string jid)
        {
            if (string.IsNullOrWhiteSpace(jid))
            {
                return null;
            }

            string trimmed = jid.Trim();
            int atIndex = trimmed.IndexOf('@');
            string user = atIndex > 0 ? trimmed.Substring(0, atIndex) : trimmed;

            int colonIndex = user.IndexOf(':');
            if (colonIndex > 0)
            {
                user = user.Substring(0, colonIndex);
            }

            int dotIndex = user.IndexOf('.');
            if (dotIndex > 0)
            {
                user = user.Substring(0, dotIndex);
            }

            return user;
        }

        private static string Normalize(string jid) => JidHelper.Normalize(jid);

        private string SelfId => _selfId == null ? null : _selfId();

        private string SelfLid => _selfLid == null ? null : _selfLid();

        private bool HasSelf =>
            !string.IsNullOrEmpty(SelfId) || !string.IsNullOrEmpty(SelfLid);

        // ---------------------------------------------------------------------
        // Dictionary surface
        // ---------------------------------------------------------------------

        /// <summary>Thread-safe copy for persist / socket handoff.</summary>
        public Dictionary<string, string> Snapshot()
        {
            lock (_sync)
            {
                return new Dictionary<string, string>(_inner, StringComparer.OrdinalIgnoreCase);
            }
        }

        public string this[string key]
        {
            get
            {
                lock (_sync)
                {
                    return _inner[key];
                }
            }
            set
            {
                bool notify = false;
                lock (_sync)
                {
                    string existing;
                    if (_inner.TryGetValue(key, out existing) &&
                        string.Equals(existing, value, StringComparison.Ordinal))
                    {
                        return;
                    }

                    _inner[key] = value;
                    notify = true;
                }

                if (notify)
                {
                    AfterMutation(key, value);
                }
            }
        }

        public int Count
        {
            get { lock (_sync) { return _inner.Count; } }
        }

        public bool IsReadOnly => false;

        public ICollection<string> Keys
        {
            get { lock (_sync) { return _inner.Keys.ToList(); } }
        }

        public ICollection<string> Values
        {
            get { lock (_sync) { return _inner.Values.ToList(); } }
        }

        IEnumerable<string> IReadOnlyDictionary<string, string>.Keys => Keys;
        IEnumerable<string> IReadOnlyDictionary<string, string>.Values => Values;

        public bool ContainsKey(string key)
        {
            lock (_sync)
            {
                return _inner.ContainsKey(key);
            }
        }

        public bool TryGetValue(string key, out string value) =>
            TryResolveAlias(key, promoteMisses: true, out value);

        /// <summary>Table + LidMapping peek without promoting a miss into <see cref="_inner"/>.</summary>
        private bool TryResolveAlias(string key, bool promoteMisses, out string value)
        {
            lock (_sync)
            {
                if (_inner.TryGetValue(key, out value))
                {
                    return true;
                }
            }

            ILidMappingMemory memory = _lidMemory;
            if (memory == null)
            {
                value = null;
                return false;
            }

            string normalized = Normalize(key);
            string paired;
            if (!memory.TryGetPairedJid(normalized, out paired) || string.IsNullOrEmpty(paired))
            {
                value = null;
                return false;
            }

            if (promoteMisses)
            {
                // Promote into the table so the next sync lookup stays local.
                this[normalized] = paired;
            }

            value = paired;
            return true;
        }

        public bool Contains(KeyValuePair<string, string> item)
        {
            lock (_sync)
            {
                return ((ICollection<KeyValuePair<string, string>>)_inner).Contains(item);
            }
        }

        public void CopyTo(KeyValuePair<string, string>[] array, int arrayIndex)
        {
            lock (_sync)
            {
                ((ICollection<KeyValuePair<string, string>>)_inner).CopyTo(array, arrayIndex);
            }
        }

        public IEnumerator<KeyValuePair<string, string>> GetEnumerator()
        {
            return Snapshot().GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        public void Add(string key, string value)
        {
            lock (_sync)
            {
                _inner.Add(key, value);
            }

            AfterMutation(key, value);
        }

        public void Add(KeyValuePair<string, string> item) => Add(item.Key, item.Value);

        public bool Remove(string key)
        {
            bool removed;
            lock (_sync)
            {
                removed = _inner.Remove(key);
            }

            if (!removed)
            {
                return false;
            }

            RaiseChanged();
            return true;
        }

        public bool Remove(KeyValuePair<string, string> item)
        {
            bool removed;
            lock (_sync)
            {
                removed = ((ICollection<KeyValuePair<string, string>>)_inner).Remove(item);
            }

            if (!removed)
            {
                return false;
            }

            RaiseChanged();
            return true;
        }

        public void Clear()
        {
            bool hadItems;
            lock (_sync)
            {
                hadItems = _inner.Count > 0;
                if (hadItems)
                {
                    _inner.Clear();
                }
            }

            if (hadItems)
            {
                RaiseChanged();
            }
        }

        private void AfterMutation(string key, string value)
        {
            lock (_sync)
            {
                if (_bulkImportDepth > 0)
                {
                    _bulkImportDirty = true;
                    if (key != null)
                    {
                        if (_bulkImportPairs == null)
                        {
                            _bulkImportPairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        }

                        _bulkImportPairs[key] = value;
                    }

                    return;
                }
            }

            RememberLidPnPair(key, value);
            RaiseChanged();
        }

        private void EndBulkImport()
        {
            bool flush;
            Dictionary<string, string> snapshot = null;
            lock (_sync)
            {
                if (_bulkImportDepth > 0)
                {
                    _bulkImportDepth--;
                }

                flush = _bulkImportDepth == 0 && _bulkImportDirty;
                if (flush)
                {
                    _bulkImportDirty = false;
                    // Only this scope's pairs: re-sending the whole table on every import
                    // re-read thousands of pairs per listing / history chunk.
                    snapshot = _bulkImportPairs;
                    _bulkImportPairs = null;
                }
            }

            if (!flush)
            {
                return;
            }

            ILidMappingMemory memory = _lidMemory;
            if (snapshot != null && snapshot.Count > 0)
            {
                memory?.RememberPairs(snapshot);
            }

            RaiseChanged();
        }

        private void RememberLidPnPair(string key, string value)
        {
            ILidMappingMemory memory = _lidMemory;
            memory?.RememberPair(key, value);
        }

        private void RaiseChanged()
        {
            lock (_sync)
            {
                _changeGeneration++;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }

        private sealed class BulkImportScope : IDisposable
        {
            private JidAliasTable _table;

            public BulkImportScope(JidAliasTable table)
            {
                _table = table;
            }

            public void Dispose()
            {
                JidAliasTable table = _table;
                if (table == null)
                {
                    return;
                }

                _table = null;
                table.EndBulkImport();
            }
        }
    }
}
