using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SQLite;
using Unison.Core.Contracts;
using Unison.Core.Contracts.Tuning;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.Persistence.Entities;

namespace Unison.Persistence
{
    /// <summary>
    /// SQLite group roster cache (same <c>unison.db</c> as Person / previews), with the
    /// last read roster of recently used groups held in RAM until that group is written.
    /// </summary>
    public sealed class GroupRosterStore : IGroupRosterStore
    {
        private readonly IAppDataPaths _paths;
        private readonly SemaphoreSlim _initLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
        private readonly VersionedSnapshotCache<List<GroupRosterMemberRow>> _rosters;

        private SQLiteAsyncConnection _connection;
        private bool _initialized;

        public GroupRosterStore(IAppDataPaths paths, IGroupRosterStoreTuning tuning)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
            if (tuning == null)
            {
                throw new ArgumentNullException(nameof(tuning));
            }

            _rosters = new VersionedSnapshotCache<List<GroupRosterMemberRow>>(
                Math.Max(1, tuning.MemoryMaxGroups),
                rows => new List<GroupRosterMemberRow>(rows));
        }

        public async Task InitializeAsync()
        {
            if (_initialized)
            {
                return;
            }

            await _initLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_initialized)
                {
                    return;
                }

                string dbPath = UnisonDatabase.PathIn(_paths);
                _connection = UnisonDatabase.OpenWriter(dbPath);
                await UnisonDatabase.PrepareWriterAsync(_connection).ConfigureAwait(false);
                await _connection.CreateTableAsync<GroupRosterMemberRow>().ConfigureAwait(false);
                _initialized = true;
                Debug.WriteLine("[GroupRosterStore] Initialized at " + dbPath);
            }
            finally
            {
                _initLock.Release();
            }
        }

        public async Task ReplaceForGroupAsync(string groupJid, IReadOnlyList<GroupMember> members)
        {
            string groupKey = NormalizeJid(groupJid);
            if (string.IsNullOrEmpty(groupKey))
            {
                return;
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await _connection.ExecuteAsync(
                    "DELETE FROM GroupRosterMember WHERE GroupJid = ?",
                    groupKey).ConfigureAwait(false);

                if (members == null || members.Count == 0)
                {
                    return;
                }

                await InsertOrReplaceAsync(ToRows(groupKey, members)).ConfigureAwait(false);
            }
            finally
            {
                _rosters.Invalidate(groupKey);
                _writeLock.Release();
            }
        }

        public async Task UpsertMembersAsync(string groupJid, IReadOnlyList<GroupMember> members)
        {
            string groupKey = NormalizeJid(groupJid);
            if (string.IsNullOrEmpty(groupKey) || members == null || members.Count == 0)
            {
                return;
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await InsertOrReplaceAsync(ToRows(groupKey, members)).ConfigureAwait(false);
            }
            finally
            {
                _rosters.Invalidate(groupKey);
                _writeLock.Release();
            }
        }

        public async Task RemoveMembersAsync(string groupJid, IReadOnlyList<string> memberJids)
        {
            string groupKey = NormalizeJid(groupJid);
            if (string.IsNullOrEmpty(groupKey) || memberJids == null || memberJids.Count == 0)
            {
                return;
            }

            var ids = new List<string>(memberJids.Count);
            for (int i = 0; i < memberJids.Count; i++)
            {
                string memberKey = NormalizeJid(memberJids[i]);
                if (!string.IsNullOrEmpty(memberKey))
                {
                    ids.Add(GroupRosterMemberRow.MakeId(groupKey, memberKey));
                }
            }

            if (ids.Count == 0)
            {
                return;
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await _connection.RunInTransactionAsync(conn =>
                {
                    for (int i = 0; i < ids.Count; i++)
                    {
                        conn.Execute("DELETE FROM GroupRosterMember WHERE Id = ?", ids[i]);
                    }
                }).ConfigureAwait(false);
            }
            finally
            {
                _rosters.Invalidate(groupKey);
                _writeLock.Release();
            }
        }

        public async Task<GroupMember> GetMemberAsync(string groupJid, string memberJid)
        {
            string groupKey = NormalizeJid(groupJid);
            string memberKey = NormalizeJid(memberJid);
            if (string.IsNullOrEmpty(groupKey) || string.IsNullOrEmpty(memberKey))
            {
                return null;
            }

            List<GroupRosterMemberRow> cached;
            if (_rosters.TryGet(groupKey, out cached))
            {
                string id = GroupRosterMemberRow.MakeId(groupKey, memberKey);
                for (int i = 0; i < cached.Count; i++)
                {
                    if (string.Equals(cached[i].Id, id, StringComparison.Ordinal))
                    {
                        return ToMember(cached[i]);
                    }
                }

                return null;
            }

            await EnsureInitializedAsync().ConfigureAwait(false);
            GroupRosterMemberRow row = await _connection
                .FindAsync<GroupRosterMemberRow>(GroupRosterMemberRow.MakeId(groupKey, memberKey))
                .ConfigureAwait(false);
            return row == null || string.IsNullOrWhiteSpace(row.MemberJid) ? null : ToMember(row);
        }

        private Task InsertOrReplaceAsync(List<GroupRosterMemberRow> rows)
        {
            if (rows.Count == 0)
            {
                return Task.CompletedTask;
            }

            return _connection.RunInTransactionAsync(conn =>
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    conn.InsertOrReplace(rows[i]);
                }
            });
        }

        private static List<GroupRosterMemberRow> ToRows(string groupKey, IReadOnlyList<GroupMember> members)
        {
            DateTime now = DateTime.UtcNow;
            var rows = new List<GroupRosterMemberRow>(members.Count);
            for (int i = 0; i < members.Count; i++)
            {
                GroupMember member = members[i];
                if (member == null || string.IsNullOrWhiteSpace(member.Jid))
                {
                    continue;
                }

                string memberKey = NormalizeJid(member.Jid);
                if (string.IsNullOrEmpty(memberKey))
                {
                    continue;
                }

                rows.Add(new GroupRosterMemberRow
                {
                    Id = GroupRosterMemberRow.MakeId(groupKey, memberKey),
                    GroupJid = groupKey,
                    MemberJid = memberKey,
                    PhoneNumber = member.PhoneNumber,
                    Lid = member.Lid,
                    DisplayName = member.DisplayName,
                    Role = (int)member.Role,
                    AvatarUrl = member.AvatarUrl,
                    AvatarFetchedAtUtc = member.AvatarFetchedAtUtc,
                    AvatarFetchFailedAtUtc = member.AvatarFetchFailedAtUtc,
                    AvatarFetchFailureReason = member.AvatarFetchFailureReason,
                    UpdatedAtUtc = now
                });
            }

            return rows;
        }

        private static GroupMember ToMember(GroupRosterMemberRow row)
        {
            return new GroupMember
            {
                Jid = row.MemberJid,
                PhoneNumber = row.PhoneNumber,
                Lid = row.Lid,
                DisplayName = row.DisplayName,
                Role = ParseRole(row.Role),
                AvatarUrl = row.AvatarUrl,
                AvatarFetchedAtUtc = row.AvatarFetchedAtUtc,
                AvatarFetchFailedAtUtc = row.AvatarFetchFailedAtUtc,
                AvatarFetchFailureReason = row.AvatarFetchFailureReason
            };
        }

        public async Task<IReadOnlyList<GroupMember>> GetForGroupAsync(string groupJid)
        {
            string groupKey = NormalizeJid(groupJid);
            if (string.IsNullOrEmpty(groupKey))
            {
                return Array.Empty<GroupMember>();
            }

            List<GroupRosterMemberRow> rows;
            if (!_rosters.TryGet(groupKey, out rows))
            {
                await EnsureInitializedAsync().ConfigureAwait(false);
                long ticket = _rosters.BeginRead(groupKey);
                List<GroupRosterMemberRow> stored = await _connection.Table<GroupRosterMemberRow>()
                    .Where(r => r.GroupJid == groupKey)
                    .ToListAsync()
                    .ConfigureAwait(false);

                rows = new List<GroupRosterMemberRow>(stored?.Count ?? 0);
                if (stored != null)
                {
                    for (int i = 0; i < stored.Count; i++)
                    {
                        if (stored[i] != null && !string.IsNullOrWhiteSpace(stored[i].MemberJid))
                        {
                            rows.Add(stored[i]);
                        }
                    }
                }

                _rosters.Store(groupKey, ticket, rows);
            }

            if (rows.Count == 0)
            {
                return Array.Empty<GroupMember>();
            }

            var list = new List<GroupMember>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                list.Add(ToMember(rows[i]));
            }

            return list;
        }

        public async Task ClearAllAsync()
        {
            await EnsureInitializedAsync().ConfigureAwait(false);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await _connection.DeleteAllAsync<GroupRosterMemberRow>().ConfigureAwait(false);
            }
            finally
            {
                _rosters.Clear();
                _writeLock.Release();
            }
        }

        private async Task EnsureInitializedAsync()
        {
            if (!_initialized)
            {
                await InitializeAsync().ConfigureAwait(false);
            }
        }

        private static GroupParticipantRole ParseRole(int value)
        {
            if (value == (int)GroupParticipantRole.SuperAdmin)
            {
                return GroupParticipantRole.SuperAdmin;
            }

            if (value == (int)GroupParticipantRole.Admin)
            {
                return GroupParticipantRole.Admin;
            }

            return GroupParticipantRole.Member;
        }

        private static string NormalizeJid(string jid)
        {
            return JidHelper.Normalize(jid);
        }
    }
}
