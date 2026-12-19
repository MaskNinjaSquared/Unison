using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Unison.Core.Models;

namespace Unison.Persistence
{
    /// <summary>
    /// Persistent storage for messages and chat metadata.
    /// Uses JSON under LocalFolder/MessageStore/{syncId}/ (Messages/, Outbox/, chats.json).
    /// Wipe rotates <see cref="LocalSettingsConstants.MessageStoreSyncId"/> so resync
    /// never fights delete-in-place on the previous generation. Pre-epoch LocalFolder
    /// trees are deleted (not migrated); upgrade sets
    /// <see cref="LocalSettingsConstants.MessageStoreForceHistoryRepair"/>.
    /// </summary>
    public class MessageStore : IMessageStore
    {
        private const string STORES_CONTAINER = "MessageStore";
        private const string MESSAGES_FOLDER = "Messages";
        private const string OUTBOX_FOLDER = "Outbox";
        private const string INCOMING_JOURNAL_FILE = "incoming_pending.jsonl";
        private const string CHATS_FILE = "chats.json";
        private const string CHATS_BACKUP_FILE = "chats.bak.json";
        private const string CHATS_TEMP_FILE = "chats.tmp.json";
        private const string CONTACT_NAMES_FILE = "contact_names.json";
        private const string PHONE_CONTACT_NAMES_FILE = "phone_contact_names.json";
        private const string JID_ALIASES_FILE = "jid_aliases.json";
        private const string MESSAGE_BACKUP_SUFFIX = ".bak";
        private const string MESSAGE_TEMP_SUFFIX = ".tmp";
        // Era 50000. Um unico JSON com 50 mil mensagens era relido, mesclado, copiado
        // e reescrito INTEIRO a cada salvamento -- inviavel no armazenamento do Lumia.
        private const int MAX_MESSAGES_PER_CHAT = 1500;

        // Faz o backup completo apenas a cada N gravacoes do mesmo arquivo, em vez de
        // toda vez (o backup custava 1 leitura + 1 copia integral por mensagem).
        private const int BACKUP_EVERY_N_SAVES = 25;

        private static readonly string[] StoreRootFiles =
        {
            CHATS_FILE,
            CHATS_BACKUP_FILE,
            CHATS_TEMP_FILE,
            CONTACT_NAMES_FILE,
            PHONE_CONTACT_NAMES_FILE,
            JID_ALIASES_FILE,
            INCOMING_JOURNAL_FILE
        };

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private const int IoBufferSize = 4096;
        private const long LargeWriteLogBytes = 256 * 1024;
        private const long SlowWriteLogMs = 500;

        private string _appLocalPath;
        private string _storesContainerPath;
        private string _storeRootPath;
        private string _messagesPath;
        private string _outboxPath;
        private string _syncId;
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _outboxLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _incomingJournalLock = new SemaphoreSlim(1, 1);
        private readonly ConcurrentQueue<PendingIncomingRecord> _incomingJournalQueue =
            new ConcurrentQueue<PendingIncomingRecord>();
        private readonly object _incomingJournalTimerLock = new object();
        private System.Threading.Timer _incomingJournalTimer;
        private static readonly TimeSpan IncomingJournalFlushDelay = TimeSpan.FromMilliseconds(150);
        private bool _initialized = false;

        // Cache em memoria das mensagens ja carregadas, por arquivo. Evita reparsear
        // o JSON inteiro do disco a cada mensagem recebida durante a sincronizacao.
        private readonly Dictionary<string, List<ChatMessage>> _messageCache =
            new Dictionary<string, List<ChatMessage>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _saveCounters =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly object _cacheLock = new object();

        // Ordem de uso do cache, para descartar o mais antigo quando encher.
        // SEM esse limite o cache retinha as mensagens de TODOS os chats abertos na
        // memoria, estourando o limite do aparelho (1 GB) e fechando o app sozinho.
        private readonly List<string> _cacheOrder = new List<string>();
        private const int MAX_CACHED_CHATS = 2;

        private readonly IAppDataPaths _paths;
        private readonly ILocalSettings _settings;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly Action<string> _log;
        private readonly Func<string> _selfFallbackName;

        public MessageStore(
            IAppDataPaths paths,
            ILocalSettings settings,
            IRuntimeDiagnostics diagnostics,
            Action<string> log = null,
            Func<string> selfFallbackName = null)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _log = log ?? (_ => { });
            _selfFallbackName = selfFallbackName ?? (() => "You");
        }

        /// <summary>
        /// Libera o cache de mensagens da memoria. Chamado pelo monitor de memoria
        /// quando o app se aproxima do limite do aparelho.
        /// </summary>
        public void ClearMemoryCache()
        {
            lock (_cacheLock)
            {
                _messageCache.Clear();
                _cacheOrder.Clear();
            }
        }

        private void TouchCache(string fileName, List<ChatMessage> messages)
        {
            lock (_cacheLock)
            {
                _messageCache[fileName] = messages;

                _cacheOrder.Remove(fileName);
                _cacheOrder.Add(fileName);

                while (_cacheOrder.Count > MAX_CACHED_CHATS)
                {
                    var oldest = _cacheOrder[0];
                    _cacheOrder.RemoveAt(0);
                    _messageCache.Remove(oldest);
                }
            }
        }

        /// <summary>
        /// Initialize the store and create necessary folders for the current sync epoch.
        /// Legacy LocalFolder/Messages is not migrated — abandoned + force history repair.
        /// </summary>
        public async Task InitializeAsync()
        {
            if (_initialized) return;

            try
            {
                await OpenOrCreateCurrentEpochAsync().ConfigureAwait(false);
                _initialized = true;
                _log(
                    $"[MessageStore] Initialized. syncId={_syncId} path={_messagesPath} local={_appLocalPath}");
                LogIo($"init root={_storeRootPath} messages={_messagesPath} outbox={_outboxPath}");
                ScheduleOrphanEpochCleanup();
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to initialize: {ex.Message}");
                _diagnostics.RecordException("messages", "io-init-failed", ex, "local=" + _appLocalPath);
                throw;
            }
        }

        private void LogIo(string message)
        {
            _log("[MessageStore.IO] " + message);
        }

        private Task OpenOrCreateCurrentEpochAsync()
        {
            _appLocalPath = _paths.LocalFolderPath;
            if (string.IsNullOrWhiteSpace(_appLocalPath))
            {
                throw new InvalidOperationException("IAppDataPaths.LocalFolderPath is empty");
            }

            _storesContainerPath = Path.Combine(_appLocalPath, STORES_CONTAINER);
            Directory.CreateDirectory(_storesContainerPath);

            string syncId = null;
            try
            {
                syncId = _settings.Get<string>(LocalSettingsConstants.MessageStoreSyncId);
            }
            catch
            {
                syncId = null;
            }

            bool createdNew = string.IsNullOrWhiteSpace(syncId);
            bool hadLegacy = createdNew && HasLegacyRootArtifacts();

            if (createdNew)
            {
                syncId = Guid.NewGuid().ToString("N");
                _settings.Set(LocalSettingsConstants.MessageStoreSyncId, syncId);
                LogIo($"epoch created syncId={syncId} legacy={hadLegacy}");

                // Upgrade path: leave legacy JSON behind and refill from WhatsApp history.
                if (hadLegacy)
                {
                    MarkForceHistoryRepair("legacy-root-detected");
                }
            }

            BindEpochFolders(syncId);
            return Task.CompletedTask;
        }

        private void BindEpochFolders(string syncId)
        {
            string root = Path.Combine(_storesContainerPath, syncId);
            string messages = Path.Combine(root, MESSAGES_FOLDER);
            string outbox = Path.Combine(root, OUTBOX_FOLDER);
            Directory.CreateDirectory(messages);
            Directory.CreateDirectory(outbox);

            _syncId = syncId;
            _storeRootPath = root;
            _messagesPath = messages;
            _outboxPath = outbox;
        }

        private bool HasLegacyRootArtifacts()
        {
            if (string.IsNullOrEmpty(_appLocalPath))
            {
                return false;
            }

            if (ItemExists(Path.Combine(_appLocalPath, MESSAGES_FOLDER)) ||
                ItemExists(Path.Combine(_appLocalPath, OUTBOX_FOLDER)))
            {
                return true;
            }

            return StoreRootFiles.Any(name => ItemExists(Path.Combine(_appLocalPath, name)));
        }

        private static bool ItemExists(string path)
        {
            return File.Exists(path) || Directory.Exists(path);
        }

        private void MarkForceHistoryRepair(string reason)
        {
            try
            {
                _settings.Set(LocalSettingsConstants.MessageStoreForceHistoryRepair, true);
                _settings.Set(LocalSettingsConstants.LastFullHistoryRepairCompletedUtc, "");
                _log(
                    $"[MessageStore] Force history repair armed ({reason}); legacy store will be deleted, not migrated.");
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to arm history repair: {ex.Message}");
            }
        }

        private void ScheduleOrphanEpochCleanup()
        {
            var container = _storesContainerPath;
            if (string.IsNullOrEmpty(container))
            {
                return;
            }

            _ = Task.Run(() =>
            {
                try
                {
                    foreach (var folderPath in Directory.GetDirectories(container))
                    {
                        string folderName = Path.GetFileName(folderPath);
                        string keepId = null;
                        try
                        {
                            keepId = _settings.Get<string>(
                                LocalSettingsConstants.MessageStoreSyncId);
                        }
                        catch
                        {
                            keepId = null;
                        }

                        if (string.IsNullOrEmpty(keepId) ||
                            string.Equals(folderName, keepId, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        try
                        {
                            Directory.Delete(folderPath, recursive: true);
                            _log(
                                $"[MessageStore] Deleted orphan epoch folder: {folderName}");
                        }
                        catch (Exception ex)
                        {
                            _log(
                                $"[MessageStore] Orphan epoch delete deferred ({folderName}): {ex.Message}");
                        }
                    }

                    DeleteLegacyRootArtifacts();
                }
                catch (Exception ex)
                {
                    _log($"[MessageStore] Orphan cleanup failed: {ex.Message}");
                }
            });
        }

        private void DeleteLegacyRootArtifacts()
        {
            if (string.IsNullOrEmpty(_appLocalPath))
            {
                return;
            }

            foreach (string folderName in new[] { MESSAGES_FOLDER, OUTBOX_FOLDER })
            {
                string folderPath = Path.Combine(_appLocalPath, folderName);
                if (!Directory.Exists(folderPath))
                {
                    continue;
                }

                try
                {
                    Directory.Delete(folderPath, recursive: true);
                    _log($"[MessageStore] Deleted legacy folder: {folderName}");
                }
                catch (Exception ex)
                {
                    _log(
                        $"[MessageStore] Legacy folder delete deferred ({folderName}): {ex.Message}");
                }
            }

            foreach (string name in StoreRootFiles)
            {
                string filePath = Path.Combine(_appLocalPath, name);
                if (!File.Exists(filePath))
                {
                    continue;
                }

                try
                {
                    File.Delete(filePath);
                    _log($"[MessageStore] Deleted legacy file: {name}");
                }
                catch (Exception ex)
                {
                    _log(
                        $"[MessageStore] Legacy file delete deferred ({name}): {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Queues incoming messages for a compact append-only journal. This write path
        /// is independent from the large per-chat JSON file, so a suspend or process
        /// termination cannot silently discard a recently decrypted message.
        /// </summary>
        public void QueuePendingIncoming(string chatJid, IEnumerable<ChatMessage> messages)
        {
            if (string.IsNullOrWhiteSpace(chatJid) || messages == null)
            {
                return;
            }

            int queued = 0;
            foreach (var message in messages)
            {
                if (message == null || message.IsFromMe || string.IsNullOrWhiteSpace(message.Id))
                {
                    continue;
                }

                _incomingJournalQueue.Enqueue(new PendingIncomingRecord
                {
                    ChatJid = chatJid,
                    Message = message
                });
                queued++;
            }

            if (queued == 0)
            {
                return;
            }

            ScheduleIncomingJournalFlush();
        }

        private void ScheduleIncomingJournalFlush()
        {
            lock (_incomingJournalTimerLock)
            {
                if (_incomingJournalTimer == null)
                {
                    _incomingJournalTimer = new System.Threading.Timer(
                        _ =>
                        {
                            _ = FlushPendingIncomingJournalSafelyAsync();
                        },
                        null,
                        (int)IncomingJournalFlushDelay.TotalMilliseconds,
                        Timeout.Infinite);
                }
            }
        }

        private async Task FlushPendingIncomingJournalSafelyAsync()
        {
            try
            {
                await FlushPendingIncomingJournalAsync();
            }
            catch
            {
                // The append method already requeues and records the failure.
            }
        }

        public async Task FlushPendingIncomingJournalAsync()
        {
            if (!_initialized)
            {
                await InitializeAsync();
            }

            lock (_incomingJournalTimerLock)
            {
                _incomingJournalTimer?.Dispose();
                _incomingJournalTimer = null;
            }

            var pending = new List<PendingIncomingRecord>();
            PendingIncomingRecord record;
            while (_incomingJournalQueue.TryDequeue(out record))
            {
                if (record?.Message != null &&
                    !string.IsNullOrWhiteSpace(record.ChatJid) &&
                    !string.IsNullOrWhiteSpace(record.Message.Id))
                {
                    pending.Add(record);
                }
            }

            if (pending.Count == 0)
            {
                return;
            }

            await _incomingJournalLock.WaitAsync();
            try
            {
                var builder = new System.Text.StringBuilder();
                foreach (var item in pending)
                {
                    builder.Append(JsonConvert.SerializeObject(item, Formatting.None));
                    builder.Append("\n");
                }

                await AppendTextAsync(
                    Path.Combine(_storeRootPath, INCOMING_JOURNAL_FILE),
                    builder.ToString()).ConfigureAwait(false);

                _diagnostics.Write(
                    "messages",
                    "incoming-journal-appended",
                    "count=" + pending.Count);
            }
            catch (Exception ex)
            {
                foreach (var item in pending)
                {
                    _incomingJournalQueue.Enqueue(item);
                }
                ScheduleIncomingJournalFlush();

                _diagnostics.RecordException(
                    "messages",
                    "incoming-journal-append-failed",
                    ex,
                    "count=" + pending.Count);
                throw;
            }
            finally
            {
                _incomingJournalLock.Release();
            }
        }

        /// <summary>The current epoch folder, for files that must follow the account like the journals here.</summary>
        public async Task<string> GetStoreRootPathAsync()
        {
            if (!_initialized)
            {
                await InitializeAsync();
            }

            return _storeRootPath;
        }

        public async Task<List<PendingIncomingRecord>> LoadPendingIncomingAsync()
        {
            if (!_initialized)
            {
                await InitializeAsync();
            }

            await FlushPendingIncomingJournalAsync();
            await _incomingJournalLock.WaitAsync();
            try
            {
                string journalPath = Path.Combine(_storeRootPath, INCOMING_JOURNAL_FILE);
                if (!File.Exists(journalPath))
                {
                    return new List<PendingIncomingRecord>();
                }

                var text = await ReadTextAsync(journalPath).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return new List<PendingIncomingRecord>();
                }

                var byMessage = new Dictionary<string, PendingIncomingRecord>(StringComparer.Ordinal);
                var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    try
                    {
                        var item = JsonConvert.DeserializeObject<PendingIncomingRecord>(line);
                        if (item?.Message == null ||
                            string.IsNullOrWhiteSpace(item.ChatJid) ||
                            string.IsNullOrWhiteSpace(item.Message.Id))
                        {
                            continue;
                        }

                        byMessage[item.ChatJid + "\u001f" + item.Message.Id] = item;
                    }
                    catch
                    {
                        // Keep reading after a partially-written final line.
                    }
                }

                return byMessage.Values.ToList();
            }
            finally
            {
                _incomingJournalLock.Release();
            }
        }

        public async Task RemovePendingIncomingAsync(IEnumerable<string> messageIds)
        {
            if (!_initialized)
            {
                await InitializeAsync();
            }

            var ids = new HashSet<string>(
                (messageIds ?? Enumerable.Empty<string>())
                    .Where(id => !string.IsNullOrWhiteSpace(id)),
                StringComparer.Ordinal);
            if (ids.Count == 0)
            {
                return;
            }

            await FlushPendingIncomingJournalAsync();
            await _incomingJournalLock.WaitAsync();
            try
            {
                string journalPath = Path.Combine(_storeRootPath, INCOMING_JOURNAL_FILE);
                if (!File.Exists(journalPath))
                {
                    return;
                }

                var text = await ReadTextAsync(journalPath).ConfigureAwait(false);
                var kept = new List<string>();
                var lines = (text ?? string.Empty).Split(
                    new[] { "\r\n", "\n" },
                    StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    try
                    {
                        var item = JsonConvert.DeserializeObject<PendingIncomingRecord>(line);
                        if (item?.Message == null ||
                            string.IsNullOrWhiteSpace(item.Message.Id) ||
                            ids.Contains(item.Message.Id))
                        {
                            continue;
                        }

                        kept.Add(JsonConvert.SerializeObject(item, Formatting.None));
                    }
                    catch
                    {
                        // Drop damaged journal lines during compaction.
                    }
                }

                if (kept.Count == 0)
                {
                    File.Delete(journalPath);
                }
                else
                {
                    await WriteTextAsync(journalPath, string.Join("\n", kept) + "\n").ConfigureAwait(false);
                }

                _diagnostics.Write(
                    "messages",
                    "incoming-journal-compacted",
                    "removed=" + ids.Count + "; remaining=" + kept.Count);
            }
            finally
            {
                _incomingJournalLock.Release();
            }
        }

        /// <summary>
        /// Stores one outgoing message in a tiny per-message file. This is the durable
        /// outbox used between the optimistic UI update and the normal batched chat-file
        /// flush, avoiding a full 1,500-message JSON rewrite on every tap of Send.
        /// </summary>
        public async Task SavePendingOutgoingAsync(string chatJid, ChatMessage message)
        {
            if (!_initialized) await InitializeAsync();
            if (string.IsNullOrWhiteSpace(chatJid) || message == null || string.IsNullOrWhiteSpace(message.Id)) return;

            await _outboxLock.WaitAsync();
            try
            {
                var envelope = new PendingOutgoingEnvelope
                {
                    ChatJid = chatJid,
                    Message = message
                };
                var json = await SerializeJsonAsync(envelope);
                await WriteTextAsync(
                    Path.Combine(_outboxPath, SanitizeFileName(message.Id) + ".json"),
                    json).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to save outgoing outbox item {message?.Id}: {ex.Message}");
                _diagnostics.RecordException("messages", "io-outbox-save-failed", ex, "id=" + message?.Id);
            }
            finally
            {
                _outboxLock.Release();
            }
        }

        public async Task<List<ChatMessage>> LoadPendingOutgoingForChatAsync(string chatJid)
        {
            if (!_initialized) await InitializeAsync();
            var result = new List<ChatMessage>();
            if (string.IsNullOrWhiteSpace(chatJid)) return result;

            await _outboxLock.WaitAsync();
            try
            {
                foreach (var file in Directory.GetFiles(_outboxPath))
                {
                    try
                    {
                        var json = await ReadTextAsync(file).ConfigureAwait(false);
                        var envelope = await DeserializeJsonAsync<PendingOutgoingEnvelope>(json);
                        if (envelope?.Message != null &&
                            string.Equals(envelope.ChatJid, chatJid, StringComparison.OrdinalIgnoreCase))
                        {
                            envelope.Message.EnsureKindFromLegacyFlags();
                            result.Add(envelope.Message);
                        }
                    }
                    catch
                    {
                        // A single damaged outbox item must not hide the rest of the chat.
                    }
                }
            }
            finally
            {
                _outboxLock.Release();
            }

            return result;
        }

        public async Task<bool> AreMessagesPersistedAsync(string chatJid, IEnumerable<string> messageIds)
        {
            if (!_initialized) await InitializeAsync();
            var ids = new HashSet<string>(
                (messageIds ?? Enumerable.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)),
                StringComparer.Ordinal);
            if (ids.Count == 0) return true;

            try
            {
                var fileName = SanitizeFileName(chatJid) + ".json";
                var diskMessages = await TryLoadMessagesFileAsync(fileName);
                if (diskMessages == null) return false;

                var storedIds = new HashSet<string>(
                    diskMessages.Where(m => m != null && !string.IsNullOrWhiteSpace(m.Id)).Select(m => m.Id),
                    StringComparer.Ordinal);
                return ids.All(storedIds.Contains);
            }
            catch
            {
                return false;
            }
        }

        public async Task RemovePendingOutgoingAsync(IEnumerable<string> messageIds)
        {
            if (!_initialized) await InitializeAsync();
            var ids = (messageIds ?? Enumerable.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (ids.Count == 0) return;

            await _outboxLock.WaitAsync();
            try
            {
                foreach (var id in ids)
                {
                    try
                    {
                        File.Delete(Path.Combine(_outboxPath, SanitizeFileName(id) + ".json"));
                    }
                    catch
                    {
                        // Best-effort cleanup; duplicate IDs are upserted in the main store.
                    }
                }
            }
            finally
            {
                _outboxLock.Release();
            }
        }

        /// <summary>
        /// Saves a single message to the chat's message file.
        /// Appends to existing messages, enforcing MAX_MESSAGES_PER_CHAT limit.
        /// </summary>
        public async Task SaveMessageAsync(string chatJid, ChatMessage message)
        {
            if (!_initialized) await InitializeAsync();

            await _writeLock.WaitAsync();
            try
            {
                var fileName = SanitizeFileName(chatJid) + ".json";
                var messages = new List<ChatMessage>(await LoadMessagesInternalAsync(fileName));
                
                // Upsert by message id so late media hydration can persist.
                int existingIndex = messages.FindIndex(m => m.Id == message.Id);
                if (existingIndex >= 0)
                {
                    messages[existingIndex] = MergeMessagePreferEnrichment(messages[existingIndex], message);
                    await SaveMessagesInternalAsync(fileName, messages);
                    _log($"[MessageStore] Updated message {message.Id} for {chatJid}");
                    return;
                }

                // Insert new message
                if (!messages.Any(m => m.Id == message.Id))
                {
                    messages.Add(message);
                    
                    // Enforce limit - keep most recent messages
                    if (messages.Count > MAX_MESSAGES_PER_CHAT)
                    {
                        messages = messages.OrderByDescending(m => m.Timestamp)
                                           .Take(MAX_MESSAGES_PER_CHAT)
                                           .OrderBy(m => m.Timestamp)
                                           .ToList();
                    }
                    
                    await SaveMessagesInternalAsync(fileName, messages);
                    _log($"[MessageStore] Saved {messages.Count} total messages for {chatJid}");
                }
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to save message: {ex.Message}");
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Saves multiple messages at once (batch operation for history sync).
        /// </summary>
        public async Task SaveMessagesAsync(string chatJid, IEnumerable<ChatMessage> newMessages)
        {
            if (!_initialized) await InitializeAsync();

            await _writeLock.WaitAsync();
            try
            {
                var fileName = SanitizeFileName(chatJid) + ".json";
                var existingMessages = new List<ChatMessage>(await LoadMessagesInternalAsync(fileName));
                var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < existingMessages.Count; i++)
                {
                    var existingId = existingMessages[i]?.Id;
                    if (!string.IsNullOrWhiteSpace(existingId))
                    {
                        indexById[existingId] = i;
                    }
                }

                // Upsert em lote. Alem de novas mensagens, isso persiste hidratacao de
                // imagem/status sem reescrever o arquivo uma vez por item.
                foreach (var msg in newMessages ?? Enumerable.Empty<ChatMessage>())
                {
                    if (msg == null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(msg.Id) && indexById.TryGetValue(msg.Id, out var existingIndex))
                    {
                        existingMessages[existingIndex] = MergeMessagePreferEnrichment(
                            existingMessages[existingIndex],
                            msg);
                    }
                    else
                    {
                        existingMessages.Add(msg);
                        if (!string.IsNullOrWhiteSpace(msg.Id))
                        {
                            indexById[msg.Id] = existingMessages.Count - 1;
                        }
                    }
                }
                
                // Enforce limit
                if (existingMessages.Count > MAX_MESSAGES_PER_CHAT)
                {
                    existingMessages = existingMessages.OrderByDescending(m => m.Timestamp)
                                                       .Take(MAX_MESSAGES_PER_CHAT)
                                                       .OrderBy(m => m.Timestamp)
                                                       .ToList();
                }
                
                await SaveMessagesInternalAsync(fileName, existingMessages);
                _log($"[MessageStore] Saved {existingMessages.Count} total messages for {chatJid}");
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to save messages batch: {ex.Message}");
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public async Task DeleteMessageAsync(string chatJid, string messageId)
        {
            if (!_initialized) await InitializeAsync();
            if (string.IsNullOrWhiteSpace(chatJid) || string.IsNullOrWhiteSpace(messageId))
            {
                return;
            }

            await _writeLock.WaitAsync();
            try
            {
                var fileName = SanitizeFileName(chatJid) + ".json";
                var messages = new List<ChatMessage>(await LoadMessagesInternalAsync(fileName));
                int removed = messages.RemoveAll(m => string.Equals(m?.Id, messageId, StringComparison.Ordinal));
                if (removed > 0)
                {
                    await SaveMessagesInternalAsync(fileName, messages);
                    _log($"[MessageStore] Removed {removed} instance(s) of message {messageId} from {chatJid}");
                }
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to delete message {messageId} from {chatJid}: {ex.Message}");
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Loads only a specific page of messages for a chat.
        /// </summary>
        public async Task<List<ChatMessage>> LoadMessagesPagedAsync(string chatJid, int skip, int take)
        {
            if (!_initialized) await InitializeAsync();

            try
            {
                var fileName = SanitizeFileName(chatJid) + ".json";
                var allMessages = await LoadMessagesInternalAsync(fileName);

                // Os dados do cache ja sao normalizados em ordem cronologica. Evita
                // OrderBy().ToList() a cada pagina, que duplicava toda a conversa em RAM.
                int safeSkip = Math.Max(0, skip);
                int safeTake = Math.Max(0, take);
                var segment = allMessages.Skip(safeSkip).Take(safeTake).ToList();
                _log($"[MessageStore] Loaded page of {segment.Count} messages (skip={safeSkip}, take={safeTake}, total={allMessages.Count}) for {chatJid}");
                return segment;
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to load paged messages: {ex.Message}");
                return new List<ChatMessage>();
            }
        }

        /// <summary>
        /// Loads active pinned messages. The underlying message list is cache-backed, so
        /// opening a chat does not parse the same JSON twice.
        /// </summary>
        public async Task<List<ChatMessage>> LoadPinnedMessagesAsync(string chatJid, int maxCount = 3)
        {
            if (!_initialized) await InitializeAsync();

            try
            {
                var fileName = SanitizeFileName(chatJid) + ".json";
                var allMessages = await LoadMessagesInternalAsync(fileName);
                DateTime nowUtc = DateTime.UtcNow;
                return allMessages
                    .Where(m => m != null && m.IsPinned &&
                                (!m.PinExpiresAtUtc.HasValue || m.PinExpiresAtUtc.Value > nowUtc))
                    .OrderByDescending(m => m.PinnedAtUtc ?? DateTime.MinValue)
                    .Take(Math.Max(1, maxCount))
                    .ToList();
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to load pinned messages: {ex.Message}");
                return new List<ChatMessage>();
            }
        }

        public async Task<ChatMessage> FindMessageByIdAsync(string chatJid, string messageId)
        {
            if (string.IsNullOrWhiteSpace(messageId)) return null;
            if (!_initialized) await InitializeAsync();

            try
            {
                var fileName = SanitizeFileName(chatJid) + ".json";
                var allMessages = await LoadMessagesInternalAsync(fileName);
                return allMessages.FirstOrDefault(m =>
                    string.Equals(m?.Id, messageId, StringComparison.Ordinal));
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to find message {messageId}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Loads all messages for a chat.
        /// </summary>
        public async Task<List<ChatMessage>> LoadMessagesAsync(string chatJid)
        {
            if (!_initialized) await InitializeAsync();

            try
            {
                var fileName = SanitizeFileName(chatJid) + ".json";
                var messages = await LoadMessagesInternalAsync(fileName);
                _log($"[MessageStore] Loaded {messages.Count} messages for {chatJid}");
                return new List<ChatMessage>(messages);
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to load messages: {ex.Message}");
                return new List<ChatMessage>();
            }
        }

        /// <summary>
        /// Saves the chat list metadata.
        /// </summary>
        public async Task SaveChatsAsync(IEnumerable<ChatItem> chats)
        {
            if (!_initialized) await InitializeAsync();

            await _writeLock.WaitAsync();
            try
            {
                string mainPath = Path.Combine(_storeRootPath, CHATS_FILE);
                string tempPath = Path.Combine(_storeRootPath, CHATS_TEMP_FILE);
                string backupPath = Path.Combine(_storeRootPath, CHATS_BACKUP_FILE);
                _log($"[MessageStore] Saving chats to: {mainPath}");
                var chatList = chats?.ToList() ?? new List<ChatItem>();
                var json = await SerializeJsonAsync(chatList);
                _log($"[MessageStore] Persisting {chatList.Count} chats to disk...");

                var stopwatch = Stopwatch.StartNew();
                var bytes = Encoding.UTF8.GetBytes(json);
                await WriteBytesAsync(tempPath, bytes).ConfigureAwait(false);

                if (FileLength(tempPath) == 0)
                {
                    throw new IOException("Temporary chats file write produced 0 bytes");
                }

                if (FileLength(mainPath) > 0)
                {
                    File.Copy(mainPath, backupPath, overwrite: true);
                }

                File.Copy(tempPath, mainPath, overwrite: true);
                File.Delete(tempPath);

                long savedSize = FileLength(mainPath);
                _log($"[MessageStore] Saved {chatList.Count} chats successfully ({savedSize} bytes written to {mainPath})");
                LogWriteIfNotable(CHATS_FILE, savedSize, stopwatch.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to save chats: {ex.GetType().Name}: {ex.Message}");
                LogIo($"save chats failed root={_storeRootPath}: {ex.GetType().Name}: {ex.Message}");
                _diagnostics.RecordException("messages", "io-chats-save-failed", ex, CHATS_FILE);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Loads the chat list metadata.
        /// </summary>
        public async Task<List<ChatItem>> LoadChatsAsync()
        {
            if (!_initialized) await InitializeAsync();

            try
            {
                _log($"[MessageStore] Looking for chats file in: {_storeRootPath}");

                var primaryChats = await TryReadChatsFromFileAsync(CHATS_FILE, "primary");
                if (primaryChats != null)
                {
                    return primaryChats;
                }

                var backupChats = await TryReadChatsFromFileAsync(CHATS_BACKUP_FILE, "backup");
                if (backupChats != null)
                {
                    _log($"[MessageStore] Recovered {backupChats.Count} chats from backup file");
                    try
                    {
                        File.Copy(
                            Path.Combine(_storeRootPath, CHATS_BACKUP_FILE),
                            Path.Combine(_storeRootPath, CHATS_FILE),
                            overwrite: true);
                        LogIo("restored chats.json from chats.bak.json");
                    }
                    catch (Exception exRestore)
                    {
                        _log($"[MessageStore] Failed to restore primary chats file from backup: {exRestore.Message}");
                    }
                    return backupChats;
                }

                _log("[MessageStore] No valid chats file found (primary and backup unavailable/invalid)");
                return new List<ChatItem>();
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to load chats: {ex.GetType().Name}: {ex.Message}");
                return new List<ChatItem>();
            }
        }

        public async Task<List<ChatItem>> RecoverChatsFromMessageFilesAsync()
        {
            if (!_initialized) await InitializeAsync();

            try
            {
                var recovered = new List<ChatItem>();

                foreach (var file in Directory.GetFiles(_messagesPath))
                {
                    string name = Path.GetFileName(file);
                    if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string jid = Path.GetFileNameWithoutExtension(name);
                    if (string.IsNullOrWhiteSpace(jid) || !jid.Contains("@"))
                    {
                        continue;
                    }

                    List<ChatMessage> messages;
                    try
                    {
                        var json = await ReadTextAsync(file).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(json))
                        {
                            continue;
                        }
                        messages = await DeserializeJsonAsync<List<ChatMessage>>(json) ?? new List<ChatMessage>();
                    }
                    catch
                    {
                        continue;
                    }

                    if (messages.Count == 0)
                    {
                        continue;
                    }

                    var latest = messages
                        .Where(m => m != null)
                        .OrderByDescending(m => m.Timestamp)
                        .FirstOrDefault();
                    if (latest == null)
                    {
                        continue;
                    }

                    bool isGroup = JidHelper.IsGroupJid(jid);
                    string stripParticipant = isGroup
                        ? ParticipantStripIdentity.PreferForDisplay(latest.ParticipantJid)
                        : null;
                    string author = ChatPreviewNormalizer.FormatListAuthorPrefix(
                        latest,
                        isGroup,
                        _selfFallbackName(),
                        stripParticipant);
                    string preview = ChatPreviewNormalizer.FormatListPreview(latest, isGroup);
                    if (string.IsNullOrWhiteSpace(preview))
                    {
                        preview = latest.IsImage ? "[Image]" : "[Media]";
                    }

                    Unison.Core.Helpers.ChatPreviewNormalizer.Normalize(
                        preview,
                        Unison.Core.Helpers.ChatPreviewNormalizer.InferKindFromMessage(latest),
                        out var kind,
                        out var cleanPreview);

                    recovered.Add(new ChatItem
                    {
                        JID = jid,
                        Name = jid.Split('@')[0],
                        LastMessage = cleanPreview,
                        LastMessageAuthor = author,
                        LastMessageParticipantJid = stripParticipant,
                        LastMessageSenderName = isGroup && !latest.IsFromMe ? latest.SenderName : null,
                        LastMessageKind = kind,
                        Timestamp = latest.Timestamp.ToString("g"),
                        LastMessageTimestampUtc = Unison.Core.Mappers.WhatsAppMapper.ToUtc(latest.Timestamp),
                        Kind = isGroup ? ChatKind.Group : ChatKind.Direct
                    });
                }

                recovered = recovered
                    .GroupBy(c => c.JID, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();

                _log($"[MessageStore] Recovered {recovered.Count} chats from message files");
                return recovered;
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed recovering chats from message files: {ex.Message}");
                return new List<ChatItem>();
            }
        }

        /// <summary>
        /// Gets the count of stored messages. O formato legado e um array JSON; portanto
        /// contar e paginar exigem a mesma leitura. Carregamos uma unica vez e servimos a
        /// pagina seguinte do cache, evitando duas desserializacoes por abertura/scroll.
        /// </summary>
        public async Task<int> GetMessageCountAsync(string chatJid)
        {
            if (!_initialized) await InitializeAsync();

            try
            {
                var fileName = SanitizeFileName(chatJid) + ".json";
                var messages = await LoadMessagesInternalAsync(fileName);
                return messages?.Count ?? 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// Deletes all stored messages for a chat.
        /// </summary>
        public async Task DeleteChatMessagesAsync(string chatJid)
        {
            // Invalida o cache em memoria deste chat, senao dados apagados
            // continuariam sendo servidos da memoria.
            var cacheKey = SanitizeFileName(chatJid) + ".json";
            lock (_cacheLock)
            {
                _messageCache.Remove(cacheKey);
                _cacheOrder.Remove(cacheKey);
                _saveCounters.Remove(cacheKey);
            }

            if (!_initialized) await InitializeAsync();

            try
            {
                var fileName = SanitizeFileName(chatJid) + ".json";
                string mainPath = Path.Combine(_messagesPath, fileName);
                if (File.Exists(mainPath))
                {
                    File.Delete(mainPath);
                    _log($"[MessageStore] Deleted messages for {chatJid}");
                }

                File.Delete(Path.Combine(_messagesPath, fileName + MESSAGE_BACKUP_SUFFIX));
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to delete messages: {ex.Message}");
            }
        }

        /// <summary>
        /// Rotates the store epoch: new syncId folder becomes active immediately;
        /// the previous tree is deleted in the background (no in-place file deletes).
        /// </summary>
        public Task WipeAllDataAsync()
        {
            return RotateEpochAsync(preserveIdentitySidecars: false, reason: "epoch-wipe");
        }

        /// <summary>
        /// Rotates the store epoch clearing chats/messages/outbox, but copies contact-name
        /// and JID-alias sidecars into the new epoch (session/auth stays elsewhere).
        /// </summary>
        public Task WipeChatsAndMessagesAsync()
        {
            return RotateEpochAsync(preserveIdentitySidecars: true, reason: "chats-messages-wipe");
        }

        private async Task RotateEpochAsync(bool preserveIdentitySidecars, string reason)
        {
            lock (_cacheLock)
            {
                _messageCache.Clear();
                _cacheOrder.Clear();
                _saveCounters.Clear();
            }

            // Drop pending journal so it cannot flush into the new epoch.
            while (_incomingJournalQueue.TryDequeue(out _))
            {
            }

            if (!_initialized) await InitializeAsync();

            await _writeLock.WaitAsync();
            string oldRoot = null;
            string oldSyncId = null;
            try
            {
                oldRoot = _storeRootPath;
                oldSyncId = _syncId;

                string newSyncId = Guid.NewGuid().ToString("N");
                // Persist before bind so concurrent orphan cleanup never deletes the new epoch.
                _settings.Set(
                    LocalSettingsConstants.MessageStoreSyncId,
                    newSyncId);
                LogIo($"rotate {reason}: syncId persisted {oldSyncId} -> {newSyncId}");
                BindEpochFolders(newSyncId);
                LogIo($"rotate {reason}: bound root={_storeRootPath}");

                if (preserveIdentitySidecars && oldRoot != null)
                {
                    CopyIdentitySidecars(oldRoot, _storeRootPath);
                }

                _log(
                    $"[MessageStore] Epoch rotated {oldSyncId} -> {newSyncId} ({reason}); resync can write immediately.");
                _diagnostics.Write("messages", "io-epoch-rotated", "reason=" + reason);
                MarkForceHistoryRepair(reason);
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to rotate epoch ({reason}): {ex.Message}");
                _diagnostics.RecordException("messages", "io-epoch-rotate-failed", ex, "reason=" + reason);
            }
            finally
            {
                _writeLock.Release();
            }

            if (oldRoot != null &&
                !string.Equals(oldRoot, _storeRootPath, StringComparison.OrdinalIgnoreCase))
            {
                var toDelete = oldRoot;
                string toDeleteName = Path.GetFileName(toDelete);
                _ = Task.Run(() =>
                {
                    try
                    {
                        if (Directory.Exists(toDelete))
                        {
                            Directory.Delete(toDelete, recursive: true);
                        }
                        _log(
                            $"[MessageStore] Deleted previous epoch folder: {toDeleteName}");
                    }
                    catch (Exception ex)
                    {
                        _log(
                            $"[MessageStore] Previous epoch delete deferred ({toDeleteName}): {ex.Message}");
                    }

                    DeleteLegacyRootArtifacts();
                });
            }
        }

        private void CopyIdentitySidecars(string from, string to)
        {
            if (from == null || to == null)
            {
                return;
            }

            string[] files =
            {
                CONTACT_NAMES_FILE,
                PHONE_CONTACT_NAMES_FILE,
                JID_ALIASES_FILE
            };

            foreach (string name in files)
            {
                try
                {
                    string source = Path.Combine(from, name);
                    if (!File.Exists(source))
                    {
                        continue;
                    }

                    File.Copy(source, Path.Combine(to, name), overwrite: true);
                    _log($"[MessageStore] Copied identity sidecar into new epoch: {name}");
                }
                catch (Exception ex)
                {
                    _log(
                        $"[MessageStore] Failed to copy identity sidecar {name}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Saves contact names for JIDs that have chats.
        /// Only saves names for JIDs present in chatJids set.
        /// </summary>
        public async Task SaveContactNamesAsync(Dictionary<string, string> allContactNames, IEnumerable<string> chatJids)
        {
            if (!_initialized) await InitializeAsync();

            await _writeLock.WaitAsync();
            try
            {
                // Filter to only save names for JIDs that have chats. Case-insensitive, like
                // the map these names come from and like the alias save below: an ordinal set
                // silently dropped any name whose key differed in case from the chat's address.
                var chatJidSet = new HashSet<string>(chatJids, StringComparer.OrdinalIgnoreCase);
                var filteredNames = allContactNames
                    .Where(kvp => chatJidSet.Contains(kvp.Key))
                    .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);

                var json = await SerializeJsonAsync(filteredNames);
                await WriteTextAsync(Path.Combine(_storeRootPath, CONTACT_NAMES_FILE), json).ConfigureAwait(false);
                _log($"[MessageStore] Saved {filteredNames.Count} contact names (filtered from {allContactNames.Count})");
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to save contact names: {ex.Message}");
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Loads persisted contact names.
        /// </summary>
        public async Task<Dictionary<string, string>> LoadContactNamesAsync()
        {
            if (!_initialized) await InitializeAsync();

            try
            {
                string path = Path.Combine(_storeRootPath, CONTACT_NAMES_FILE);
                if (!File.Exists(path))
                {
                    _log("[MessageStore] No contact names file found");
                    return new Dictionary<string, string>();
                }

                var json = await ReadTextAsync(path).ConfigureAwait(false);
                var names = await DeserializeJsonAsync<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();
                _log($"[MessageStore] Loaded {names.Count} contact names");
                return names;
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to load contact names: {ex.Message}");
                return new Dictionary<string, string>();
            }
        }

        /// <summary>
        /// Saves local phone contact overlay names for JIDs that have chats.
        /// </summary>
        public async Task SavePhoneContactNamesAsync(Dictionary<string, string> allPhoneNames, IEnumerable<string> chatJids)
        {
            if (!_initialized) await InitializeAsync();

            await _writeLock.WaitAsync();
            try
            {
                var chatJidSet = new HashSet<string>(chatJids, StringComparer.OrdinalIgnoreCase);
                var filteredNames = allPhoneNames
                    .Where(kvp => chatJidSet.Contains(kvp.Key))
                    .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);

                var json = await SerializeJsonAsync(filteredNames);
                await WriteTextAsync(Path.Combine(_storeRootPath, PHONE_CONTACT_NAMES_FILE), json).ConfigureAwait(false);
                _log($"[MessageStore] Saved {filteredNames.Count} phone contact names (filtered from {allPhoneNames.Count})");
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to save phone contact names: {ex.Message}");
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Loads persisted local phone contact overlay names.
        /// </summary>
        public async Task<Dictionary<string, string>> LoadPhoneContactNamesAsync()
        {
            if (!_initialized) await InitializeAsync();

            try
            {
                string path = Path.Combine(_storeRootPath, PHONE_CONTACT_NAMES_FILE);
                if (!File.Exists(path))
                {
                    _log("[MessageStore] No phone contact names file found");
                    return new Dictionary<string, string>();
                }

                var json = await ReadTextAsync(path).ConfigureAwait(false);
                var names = await DeserializeJsonAsync<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();
                _log($"[MessageStore] Loaded {names.Count} phone contact names");
                return names;
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to load phone contact names: {ex.Message}");
                return new Dictionary<string, string>();
            }
        }

        /// <summary>
        /// Saves PN/LID alias mappings relevant to the current chat list so restart-time canonicalization can recover.
        /// </summary>
        public async Task SaveJidAliasesAsync(Dictionary<string, string> allAliases, IEnumerable<string> chatJids)
        {
            if (!_initialized) await InitializeAsync();

            await _writeLock.WaitAsync();
            try
            {
                var chatJidSet = new HashSet<string>(
                    (chatJids ?? Enumerable.Empty<string>())
                        .Where(j => !string.IsNullOrWhiteSpace(j)),
                    StringComparer.OrdinalIgnoreCase);

                var filteredAliases = (allAliases ?? new Dictionary<string, string>())
                    .Where(kvp =>
                        !string.IsNullOrWhiteSpace(kvp.Key) &&
                        !string.IsNullOrWhiteSpace(kvp.Value) &&
                        (chatJidSet.Contains(kvp.Key) || chatJidSet.Contains(kvp.Value)))
                    .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);

                var json = await SerializeJsonAsync(filteredAliases);
                await WriteTextAsync(Path.Combine(_storeRootPath, JID_ALIASES_FILE), json).ConfigureAwait(false);
                _log($"[MessageStore] Saved {filteredAliases.Count} JID aliases (filtered from {allAliases?.Count ?? 0})");
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to save JID aliases: {ex.Message}");
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Loads persisted PN/LID alias mappings.
        /// </summary>
        public async Task<Dictionary<string, string>> LoadJidAliasesAsync()
        {
            if (!_initialized) await InitializeAsync();

            try
            {
                string path = Path.Combine(_storeRootPath, JID_ALIASES_FILE);
                if (!File.Exists(path))
                {
                    _log("[MessageStore] No JID alias file found");
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                var json = await ReadTextAsync(path).ConfigureAwait(false);
                var aliases = await DeserializeJsonAsync<Dictionary<string, string>>(json)
                    ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _log($"[MessageStore] Loaded {aliases.Count} JID aliases");
                return new Dictionary<string, string>(aliases, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to load JID aliases: {ex.Message}");
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        #region Private Helpers

        /// <summary>
        /// Le as mensagens servindo do cache em memoria quando possivel.
        /// Antes, cada mensagem recebida reparseava o JSON inteiro do disco --
        /// principal causa do travamento durante a sincronizacao de historico.
        /// </summary>
        private async Task<List<ChatMessage>> LoadMessagesInternalAsync(string fileName)
        {
            lock (_cacheLock)
            {
                if (_messageCache.TryGetValue(fileName, out var cached))
                {
                    _cacheOrder.Remove(fileName);
                    _cacheOrder.Add(fileName);
                    return cached;
                }
            }

            var loaded = NormalizeMessagesForStorage(await LoadMessagesFromDiskAsync(fileName));
            TouchCache(fileName, loaded);
            return loaded;
        }

        private async Task<List<ChatMessage>> LoadMessagesFromDiskAsync(string fileName)
        {
            try
            {
                bool primaryHasData = await MessageFileHasDataAsync(fileName);
                var primary = await TryLoadMessagesFileAsync(fileName);
                var backup = await TryLoadMessagesFileAsync(fileName + MESSAGE_BACKUP_SUFFIX);

                if (primary == null)
                {
                    if (backup != null)
                    {
                        _log($"[MessageStore] Primary message file unreadable for {fileName}; using backup with {backup.Count} messages");
                        return backup;
                    }

                    if (primaryHasData)
                    {
                        throw new IOException($"Message file {fileName} exists but could not be read");
                    }

                    return new List<ChatMessage>();
                }

                if (primary.Count == 0)
                {
                    return backup ?? new List<ChatMessage>();
                }

                if (backup != null && ShouldMergeMessageBackup(primary, backup))
                {
                    var merged = MergeMessages(primary, backup);
                    _log($"[MessageStore] Recovered {merged.Count - primary.Count} message(s) from backup for {fileName}");
                    return merged;
                }

                return primary;
            }
            catch (Exception ex)
            {
                _log($"[MessageStore] Failed to load messages from {fileName}: {ex.GetType().Name}: {ex.Message}");
                throw;
            }
        }

        private async Task SaveMessagesInternalAsync(string fileName, List<ChatMessage> messages)
        {
            messages = NormalizeMessagesForStorage(messages);

            // O bloco de backup abaixo custa 1 leitura integral + 1 copia integral do
            // arquivo. Executa-lo a CADA mensagem inviabilizava a sincronizacao, entao
            // agora roda apenas periodicamente (a protecao contra corrupcao continua,
            // so que amortizada).
            int contador;
            lock (_cacheLock)
            {
                _saveCounters.TryGetValue(fileName, out contador);
                contador++;
                _saveCounters[fileName] = contador;
            }
            bool fazerBackup = (contador % BACKUP_EVERY_N_SAVES) == 1;

            string mainPath = Path.Combine(_messagesPath, fileName);
            List<ChatMessage> backupMessages = null;
            if (fazerBackup)
            {
                backupMessages = await TryLoadMessagesFileAsync(fileName + MESSAGE_BACKUP_SUFFIX);
            }
            if (fazerBackup && File.Exists(mainPath))
            {
                if (FileLength(mainPath) > 0)
                {
                    var currentMessages = await TryLoadMessagesFileAsync(fileName);
                    if (currentMessages != null &&
                        currentMessages.Count > 0 &&
                        (backupMessages == null || currentMessages.Count >= backupMessages.Count))
                    {
                        File.Copy(mainPath, mainPath + MESSAGE_BACKUP_SUFFIX, overwrite: true);
                    }
                    else if (backupMessages != null && backupMessages.Count > 0)
                    {
                        _log($"[MessageStore] Preserved larger message backup for {fileName}: current={currentMessages?.Count ?? -1}, backup={backupMessages.Count}");
                    }
                }
            }

            if (backupMessages != null && backupMessages.Count > messages.Count + 10)
            {
                int before = messages.Count;
                messages = NormalizeMessagesForStorage(MergeMessages(messages, backupMessages));
                _log($"[MessageStore] Save protected by backup merge for {fileName}: before={before}, backup={backupMessages.Count}, merged={messages.Count}");
            }

            // O cache deve apontar para a versao final, inclusive depois de uma
            // recuperacao pelo backup.
            TouchCache(fileName, messages);

            var json = await SerializeJsonAsync(messages);
            var stopwatch = Stopwatch.StartNew();
            var bytes = Encoding.UTF8.GetBytes(json);
            string tempPath = mainPath + MESSAGE_TEMP_SUFFIX;
            try
            {
                await WriteBytesAsync(tempPath, bytes).ConfigureAwait(false);

                if (FileLength(tempPath) == 0 && messages.Count > 0)
                {
                    throw new IOException("Temporary message file write produced 0 bytes");
                }

                File.Copy(tempPath, mainPath, overwrite: true);
                File.Delete(tempPath);
            }
            catch (Exception ex)
            {
                LogIo($"save {fileName} failed ({bytes.Length} bytes): {ex.GetType().Name}: {ex.Message}");
                _diagnostics.RecordException("messages", "io-messages-save-failed", ex, fileName);
                throw;
            }

            LogWriteIfNotable(fileName, bytes.Length, stopwatch.ElapsedMilliseconds);
        }

        private static List<ChatMessage> NormalizeMessagesForStorage(IEnumerable<ChatMessage> messages)
        {
            if (messages == null)
            {
                return new List<ChatMessage>();
            }

            // Mantem a ordem estavel e o teto de armazenamento sem criar uma
            // segunda lista em cada leitura paginada.
            var normalized = messages
                .Where(m => m != null && !IsLegacyReactionRow(m))
                .OrderBy(m => m.Timestamp)
                .ThenBy(m => m.Id ?? string.Empty, StringComparer.Ordinal)
                .ToList();

            foreach (var message in normalized)
            {
                message.EnsureKindFromLegacyFlags();
            }

            if (normalized.Count > MAX_MESSAGES_PER_CHAT)
            {
                normalized.RemoveRange(0, normalized.Count - MAX_MESSAGES_PER_CHAT);
            }

            return normalized;
        }

        private static bool IsLegacyReactionRow(ChatMessage message)
        {
            if (message == null || string.IsNullOrWhiteSpace(message.Content))
            {
                return false;
            }

            return message.Content.StartsWith("[Reaction]", StringComparison.OrdinalIgnoreCase);
        }

        private async Task<List<ChatMessage>> TryLoadMessagesFileAsync(string fileName)
        {
            try
            {
                string path = Path.Combine(_messagesPath, fileName);
                if (!File.Exists(path))
                {
                    return null;
                }

                var json = await ReadTextAsync(path).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new List<ChatMessage>();
                }

                return await DeserializeJsonAsync<List<ChatMessage>>(json) ?? new List<ChatMessage>();
            }
            catch (Exception ex)
            {
                LogIo($"read {fileName} failed: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        private Task<bool> MessageFileHasDataAsync(string fileName)
        {
            try
            {
                string path = Path.Combine(_messagesPath, fileName);
                return Task.FromResult(File.Exists(path) && FileLength(path) > 0);
            }
            catch
            {
                return Task.FromResult(true);
            }
        }

        private static bool ShouldMergeMessageBackup(List<ChatMessage> primary, List<ChatMessage> backup)
        {
            if (backup == null || backup.Count == 0 || primary == null)
            {
                return false;
            }

            return backup.Count > primary.Count + 10 || primary.Count == 0;
        }

        private static List<ChatMessage> MergeMessages(List<ChatMessage> primary, List<ChatMessage> backup)
        {
            var merged = new Dictionary<string, ChatMessage>(StringComparer.Ordinal);
            foreach (var message in backup.Concat(primary))
            {
                if (message == null)
                {
                    continue;
                }

                var key = !string.IsNullOrWhiteSpace(message.Id)
                    ? message.Id
                    : $"{message.Timestamp.Ticks}:{message.IsFromMe}:{message.SenderName}:{message.Content}";
                if (merged.TryGetValue(key, out var existing))
                {
                    merged[key] = MergeMessagePreferEnrichment(existing, message);
                }
                else
                {
                    merged[key] = message;
                }
            }

            return merged.Values
                .OrderBy(m => m.Timestamp)
                .ThenBy(m => m.Id)
                .ToList();
        }

        /// <summary>
        /// Prefer incoming content/media, but keep a stronger participant/sender when
        /// a later upsert arrives without group author metadata.
        /// </summary>
        private static ChatMessage MergeMessagePreferEnrichment(ChatMessage existing, ChatMessage incoming)
        {
            if (existing == null) return incoming;
            if (incoming == null) return existing;

            if (string.IsNullOrWhiteSpace(incoming.ParticipantJid) &&
                !string.IsNullOrWhiteSpace(existing.ParticipantJid))
            {
                incoming.ParticipantJid = existing.ParticipantJid;
            }

            if (string.IsNullOrWhiteSpace(incoming.SenderName) &&
                !string.IsNullOrWhiteSpace(existing.SenderName))
            {
                incoming.SenderName = existing.SenderName;
            }

            return incoming;
        }

        private async Task<List<ChatItem>> TryReadChatsFromFileAsync(string fileName, string label)
        {
            string path = Path.Combine(_storeRootPath, fileName);
            if (!File.Exists(path))
            {
                _log($"[MessageStore] No {label} chats file found ({fileName})");
                return null;
            }

            long size = FileLength(path);
            _log($"[MessageStore] Found {label} chats file: {path}, size: {size} bytes");
            if (size == 0)
            {
                _log($"[MessageStore] {label} chats file is 0 bytes");
                return null;
            }

            var json = await ReadTextAsync(path).ConfigureAwait(false);
            _log($"[MessageStore] Read {json.Length} characters from {label} chats file");
            if (string.IsNullOrWhiteSpace(json))
            {
                _log($"[MessageStore] {label} chats file content is empty");
                return null;
            }

            var chats = await DeserializeJsonAsync<List<ChatItem>>(json);
            if (chats == null)
            {
                _log($"[MessageStore] {label} chats file JSON deserialize returned null");
                return null;
            }

            _log($"[MessageStore] Loaded {chats.Count} chats from {label} file");
            return chats;
        }

        /// <summary>
        /// JSON serialization is CPU-bound. Running it off the UI thread prevents
        /// long message histories from freezing navigation and input on Windows Mobile.
        /// </summary>
        private static Task<string> SerializeJsonAsync<T>(T value)
        {
            return Task.Run(() => JsonConvert.SerializeObject(value, Formatting.None));
        }

        private static Task<T> DeserializeJsonAsync<T>(string json)
        {
            return Task.Run(() => JsonConvert.DeserializeObject<T>(json));
        }

        private string SanitizeFileName(string input)
        {
            // Replace invalid filename characters
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            return new string(input.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        }

        private static long FileLength(string path)
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }

        private static async Task<string> ReadTextAsync(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, IoBufferSize, useAsync: true))
            using (var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true))
            {
                return await reader.ReadToEndAsync().ConfigureAwait(false);
            }
        }

        private static async Task WriteBytesAsync(string path, byte[] bytes)
        {
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, IoBufferSize, useAsync: true))
            {
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }

        private static Task WriteTextAsync(string path, string text)
        {
            return WriteBytesAsync(path, Utf8NoBom.GetBytes(text ?? string.Empty));
        }

        private static async Task AppendTextAsync(string path, string text)
        {
            var bytes = Utf8NoBom.GetBytes(text ?? string.Empty);
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None, IoBufferSize, useAsync: true))
            {
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }

        private void LogWriteIfNotable(string fileName, long bytes, long elapsedMs)
        {
            if (bytes >= LargeWriteLogBytes || elapsedMs >= SlowWriteLogMs)
            {
                LogIo($"wrote {fileName} bytes={bytes} ms={elapsedMs}");
            }
        }

        #endregion
    }

    /// <summary>One outbox file. Named in Default.rd.xml so .NET Native keeps it for Newtonsoft.</summary>
    internal sealed class PendingOutgoingEnvelope
    {
        public string ChatJid { get; set; }
        public ChatMessage Message { get; set; }
    }
}

