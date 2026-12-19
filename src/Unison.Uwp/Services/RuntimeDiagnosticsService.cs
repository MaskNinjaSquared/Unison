using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unison.Background;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers.Connection;
using Unison.Core.Helpers.Diagnostics;
using Unison.Core.Models;
using Unison.Uwp.Helpers;
using Unison.Uwp.Transport;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace Unison.Uwp.Services
{
    /// <summary>
    /// Lightweight always-on runtime journal for the refactor baseline.
    ///
    /// Design goals for 512 MB phones:
    /// - callers never wait for disk I/O;
    /// - bounded in-memory queues;
    /// - no message text, contact names or raw protocol payloads;
    /// - small rotating files in LocalState;
    /// - periodic snapshots that make deadlocks and silent sockets measurable.
    /// </summary>
    public sealed class RuntimeDiagnosticsService : IRuntimeDiagnostics
    {
        private const string DiagnosticsFolderName = "Diagnostics";
        private const string CurrentLogName = "runtime-current.log";
        private const string PreviousLogName = "runtime-previous.log";
        private const int MaxPendingLines = 240;
        private const int MaxRecentLines = 180;
        private const int MaxCallTimelineLines = 40;
        private const int FlushBatchSize = 120;
        private const ulong MaxLogBytes = 768UL * 1024UL;
        private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(30);

        private static readonly Lazy<RuntimeDiagnosticsService> LazyInstance =
            new Lazy<RuntimeDiagnosticsService>(() => new RuntimeDiagnosticsService());

        private readonly ConcurrentQueue<string> _pendingLines = new ConcurrentQueue<string>();
        private readonly object _recentLock = new object();
        private readonly Queue<string> _recentLines = new Queue<string>();
        private readonly Queue<string> _callTimeline = new Queue<string>();
        private readonly SemaphoreSlim _flushLock = new SemaphoreSlim(1, 1);
        private readonly string _runId = Guid.NewGuid().ToString("N").Substring(0, 8);
        private Timer _flushTimer;
        private Timer _healthTimer;
        private int _pendingCount;
        private int _started;
        private int _healthSamplingStarted;
        private int _flushRequested;
        private int _droppedLineCount;
        private long _uiHoldTimeoutCount;
        private readonly LifecycleBaseline _baseline = new LifecycleBaseline();
        private string _lastHealthFingerprint;
        private IRuntimeSnapshotSource _snapshotSource;
        private Func<CallRuntimeDiagnostics> _callDiagnosticsSource;

        public static RuntimeDiagnosticsService Instance
        {
            get { return LazyInstance.Value; }
        }

        private RuntimeDiagnosticsService()
        {
        }

        /// <summary>Wires what health snapshots sample (avoids a static Instance lookup).</summary>
        public void AttachSnapshotSource(IRuntimeSnapshotSource source)
        {
            _snapshotSource = source;
        }

        /// <summary>Optional active-call fields for the health snapshot (CallFacade).</summary>
        public void AttachCallDiagnosticsSource(Func<CallRuntimeDiagnostics> source)
        {
            _callDiagnosticsSource = source;
        }

        public bool IsVerboseLoggingEnabled => VerboseLog.IsEnabled;

        public void SetVerboseLogging(bool enabled, string source)
        {
            VerboseLog.Set(enabled, source ?? "diagnostics");
        }

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0)
            {
                return;
            }

            try
            {
                TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
            }
            catch
            {
            }

            _flushTimer = new Timer(FlushTimerCallback, null, FlushInterval, FlushInterval);
            Write("lifecycle", "runtime-journal-start", BuildEnvironmentLine());
        }

        public void StartHealthSampling()
        {
            if (Interlocked.Exchange(ref _healthSamplingStarted, 1) != 0)
            {
                return;
            }

            _healthTimer = new Timer(HealthTimerCallback, null, TimeSpan.FromSeconds(8), HealthInterval);
            Write("health", "sampling-start", "intervalSeconds=" + (int)HealthInterval.TotalSeconds);
        }

        public long UiHoldTimeoutCount => Interlocked.Read(ref _uiHoldTimeoutCount);

        public void Write(string category, string eventName, string details = null)
        {
            try
            {
                if (string.Equals(category, "ui-hold", StringComparison.Ordinal) &&
                    string.Equals(eventName, "ui-hold-timeout", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _uiHoldTimeoutCount);
                }

                // Same Phase source as the health dump's Active call block.
                _baseline.SetCallActive(IsCallActiveForBaseline());
                _baseline.Observe(category, eventName, details, DateTime.UtcNow);

                string line = string.Format(
                    "{0:O}|run={1}|tid={2}|{3}|{4}|{5}",
                    DateTime.UtcNow,
                    _runId,
                    (Task.CurrentId ?? 0),
                    Clean(category),
                    Clean(eventName),
                    Clean(details));

                int count = Interlocked.Increment(ref _pendingCount);
                if (count > MaxPendingLines)
                {
                    Interlocked.Decrement(ref _pendingCount);
                    Interlocked.Increment(ref _droppedLineCount);
                    return;
                }

                _pendingLines.Enqueue(line);
                lock (_recentLock)
                {
                    _recentLines.Enqueue(line);
                    while (_recentLines.Count > MaxRecentLines)
                    {
                        _recentLines.Dequeue();
                    }

                    // Call lifecycle must survive ui-hold / offline flood in the shared ring.
                    if (string.Equals(Clean(category), "call", StringComparison.Ordinal))
                    {
                        _callTimeline.Enqueue(line);
                        while (_callTimeline.Count > MaxCallTimelineLines)
                        {
                            _callTimeline.Dequeue();
                        }
                    }
                }

                Debug.WriteLine("[Runtime] " + line);
                if (count >= 24 && Interlocked.Exchange(ref _flushRequested, 1) == 0)
                {
                    _ = FlushAsync("threshold");
                }
            }
            catch
            {
                // Diagnostics must never interfere with the application.
            }
        }

        public void RecordException(string category, string eventName, Exception exception, string details = null)
        {
            string exceptionText = exception == null
                ? "<no exception>"
                : exception.GetType().FullName + ": " + exception.Message + " | " + exception.StackTrace;
            Write(category, eventName, string.IsNullOrWhiteSpace(details)
                ? exceptionText
                : details + " | " + exceptionText);
        }

        public string GetRecentText()
        {
            lock (_recentLock)
            {
                return string.Join(Environment.NewLine, _recentLines.ToArray());
            }
        }

        /// <summary>Pinned call|* lines that are not drowned by ui-hold flood.</summary>
        public string GetCallTimelineText()
        {
            lock (_recentLock)
            {
                return _callTimeline.Count == 0
                    ? string.Empty
                    : string.Join(Environment.NewLine, _callTimeline.ToArray());
            }
        }

        public RuntimeDiagnosticsSnapshot CaptureSnapshot()
        {
            try
            {
                var source = _snapshotSource;
                if (source == null)
                {
                    return ApplyWaWebClientVersion(new RuntimeDiagnosticsSnapshot
                    {
                        CapturedUtc = DateTime.UtcNow,
                        ConnectionStatus = "whatsapp-not-attached",
                        WebPSupportEnabled = Helpers.WebPHelpers.HasWebPCodec,
                        WebPApiContract7 = Helpers.WebPHelpers.HasApiContract7,
                        WebPDecoderIdListed = Helpers.WebPHelpers.WebPDecoderIdListed,
                        WebPDecodeStatus = Helpers.WebPDecoder.LastDecodeStatus,
                        WebPLibInPackage = Helpers.WebPDecoder.LibWebPInPackage,
                        WebPSharpYuvInPackage = Helpers.WebPDecoder.LibSharpYuvInPackage
                    });
                }

                RuntimeDiagnosticsSnapshot snapshot = source.CaptureRuntimeSnapshot();
                snapshot.UiHoldTimeoutCount = UiHoldTimeoutCount;
                snapshot.LifecycleBaseline = _baseline.ToDisplayLines();
                ApplyCallDiagnostics(snapshot);
                return ApplyWaWebClientVersion(snapshot);
            }
            catch (Exception ex)
            {
                RecordException("health", "snapshot-failed", ex);
                return ApplyWaWebClientVersion(new RuntimeDiagnosticsSnapshot
                {
                    CapturedUtc = DateTime.UtcNow,
                    ConnectionStatus = "snapshot-error"
                });
            }
        }

        private static RuntimeDiagnosticsSnapshot ApplyWaWebClientVersion(
            RuntimeDiagnosticsSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return null;
            }

            try
            {
                string raw = LocalSettingsAccess.Current.Get<string>(
                    LocalSettingsConstants.WaWebClientVersion);
                int[] version = WaWebClientVersion.Resolve(raw);
                snapshot.WaWebClientVersion =
                    version[0] + "." + version[1] + "." + version[2];
            }
            catch
            {
                snapshot.WaWebClientVersion = snapshot.WaWebClientVersion ?? "<none>";
            }

            return snapshot;
        }

        public async Task FlushAsync(string reason)
        {
            if (!await _flushLock.WaitAsync(0))
            {
                return;
            }

            try
            {
                Interlocked.Exchange(ref _flushRequested, 0);
                var batch = new List<string>(FlushBatchSize + 1);
                string line;
                while (batch.Count < FlushBatchSize && _pendingLines.TryDequeue(out line))
                {
                    Interlocked.Decrement(ref _pendingCount);
                    batch.Add(line);
                }

                int dropped = Interlocked.Exchange(ref _droppedLineCount, 0);
                if (dropped > 0)
                {
                    batch.Insert(0, string.Format(
                        "{0:O}|run={1}|tid={2}|runtime|lines-dropped|count={3}",
                        DateTime.UtcNow,
                        _runId,
                        (Task.CurrentId ?? 0),
                        dropped));
                }

                if (batch.Count == 0)
                {
                    return;
                }

                StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                    DiagnosticsFolderName,
                    CreationCollisionOption.OpenIfExists);
                StorageFile current = await folder.CreateFileAsync(CurrentLogName, CreationCollisionOption.OpenIfExists);
                await RotateIfNeededAsync(folder, current);
                current = await folder.CreateFileAsync(CurrentLogName, CreationCollisionOption.OpenIfExists);
                await FileIO.AppendTextAsync(current, string.Join(Environment.NewLine, batch) + Environment.NewLine);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Runtime] Flush failed (" + reason + "): " + ex.Message);
            }
            finally
            {
                _flushLock.Release();
            }

            if (Volatile.Read(ref _pendingCount) > 0 && Interlocked.Exchange(ref _flushRequested, 1) == 0)
            {
                _ = FlushAsync("remaining");
            }
        }

        public async Task<string> ExportReportAsync()
        {
            try
            {
                Write("diagnostics", "export-requested");
                await FlushAsync("export");

                string report = await BuildFullReportAsync();

                try
                {
                    var picker = new FileSavePicker();
                    picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                    picker.FileTypeChoices.Add("Text report", new List<string> { ".txt" });
                    picker.SuggestedFileName = "unison_diagnostics_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    StorageFile destination = await picker.PickSaveFileAsync();
                    if (destination != null)
                    {
                        await FileIO.WriteTextAsync(destination, report);
                        return destination.Path;
                    }
                }
                catch (Exception pickerEx)
                {
                    RecordException("diagnostics", "export-picker-failed", pickerEx);
                }

                // Mobile / picker cancelled: always land a copy under LocalState.
                return await WriteReportToLocalFolderAsync(report);
            }
            catch (Exception ex)
            {
                RecordException("diagnostics", "export-failed", ex);
                return "Error: " + ex.Message;
            }
        }

        public async Task<string> SaveReportToLocalFolderAsync()
        {
            try
            {
                Write("diagnostics", "save-local-requested");
                await FlushAsync("save-local");
                string report = await BuildFullReportAsync();
                return await WriteReportToLocalFolderAsync(report);
            }
            catch (Exception ex)
            {
                RecordException("diagnostics", "save-local-failed", ex);
                return "Error: " + ex.Message;
            }
        }

        private async Task<string> WriteReportToLocalFolderAsync(string report)
        {
            StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                DiagnosticsFolderName,
                CreationCollisionOption.OpenIfExists);
            string name = "unison_diagnostics_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
            StorageFile file = await folder.CreateFileAsync(name, CreationCollisionOption.GenerateUniqueName);
            await FileIO.WriteTextAsync(file, report ?? string.Empty);
            Write("diagnostics", "save-local-ok", file.Path);
            return file.Path;
        }

        public async Task ClearAsync()
        {
            try
            {
                string ignored;
                while (_pendingLines.TryDequeue(out ignored))
                {
                }
                Interlocked.Exchange(ref _pendingCount, 0);

                lock (_recentLock)
                {
                    _recentLines.Clear();
                }

                StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                    DiagnosticsFolderName,
                    CreationCollisionOption.OpenIfExists);
                await DeleteIfExistsAsync(folder, CurrentLogName);
                await DeleteIfExistsAsync(folder, PreviousLogName);
                await DeleteRootFileIfExistsAsync(SocketBrokerConstants.BrokerLogFile);
                await BrokerFrameJournal.ClearAsync();
                Write("diagnostics", "logs-cleared");
            }
            catch (Exception ex)
            {
                RecordException("diagnostics", "clear-failed", ex);
            }
        }

        private async Task<string> BuildFullReportAsync()
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== UNISON V6.7.3 RELIABLE OUT-OF-PROCESS BROKER DIAGNOSTICS ===");
            sb.AppendLine("Generated: " + DateTimeOffset.Now.ToString("O"));
            sb.AppendLine("Run id: " + _runId);
            sb.AppendLine(BuildEnvironmentLine());
            sb.AppendLine();
            sb.AppendLine(CaptureSnapshot().ToDisplayText());
            sb.AppendLine("=== PREVIOUS RUNTIME LOG ===");
            sb.AppendLine(await ReadLogFileAsync(PreviousLogName));
            sb.AppendLine("=== CURRENT RUNTIME LOG ===");
            sb.AppendLine(await ReadLogFileAsync(CurrentLogName));
            sb.AppendLine("=== SOCKET BROKER LOG ===");
            sb.AppendLine(await ReadRootLogFileAsync(SocketBrokerConstants.BrokerLogFile));
            string callTimeline = GetCallTimelineText();
            sb.AppendLine("=== CALL TIMELINE ===");
            sb.AppendLine(string.IsNullOrWhiteSpace(callTimeline) ? "<empty>" : callTimeline);
            sb.AppendLine("=== RECENT IN-MEMORY EVENTS ===");
            sb.AppendLine(GetRecentText());
            return sb.ToString();
        }

        private bool IsCallActiveForBaseline()
        {
            Func<CallRuntimeDiagnostics> source = _callDiagnosticsSource;
            if (source == null)
            {
                return false;
            }

            CallRuntimeDiagnostics call;
            try
            {
                call = source();
            }
            catch
            {
                return false;
            }

            if (call == null || string.IsNullOrWhiteSpace(call.CallId))
            {
                return false;
            }

            string phase = call.Phase;
            return !string.IsNullOrWhiteSpace(phase) &&
                   !string.Equals(phase, "Ended", StringComparison.Ordinal);
        }

        private void ApplyCallDiagnostics(RuntimeDiagnosticsSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            Func<CallRuntimeDiagnostics> source = _callDiagnosticsSource;
            if (source == null)
            {
                return;
            }

            CallRuntimeDiagnostics call;
            try
            {
                call = source();
            }
            catch
            {
                return;
            }

            if (call == null)
            {
                return;
            }

            snapshot.CallId = call.CallId;
            snapshot.CallPhase = call.Phase;
            snapshot.CallIsInbound = call.IsInbound;
            snapshot.CallIsMuted = call.IsMuted;
            snapshot.CallHasCallKey = call.HasCallKey;
            snapshot.CallHasRelayKey = call.HasRelayKey;
            snapshot.CallRelayEndpointCount = call.RelayEndpointCount;
            snapshot.CallMediaLoop = call.MediaLoop;
            snapshot.CallMediaReady = call.MediaReady;
            snapshot.CallUnprotectFailCount = call.UnprotectFailCount;
            snapshot.CallDecodedAudioFrames = call.DecodedAudioFrames;
            snapshot.CallPacketsSent = call.PacketsSent;
            snapshot.CallPeerMediaLid = call.PeerMediaLid;
            snapshot.CallDialDeadlineUtc = call.DialDeadlineUtc;
            snapshot.CallLastTag = call.LastCallTag;
            snapshot.CallLastDecision = call.LastCallDecision;
        }

        private static async Task RotateIfNeededAsync(StorageFolder folder, StorageFile current)
        {
            try
            {
                var properties = await current.GetBasicPropertiesAsync();
                if (properties.Size < MaxLogBytes)
                {
                    return;
                }

                await DeleteIfExistsAsync(folder, PreviousLogName);
                await current.RenameAsync(PreviousLogName, NameCollisionOption.ReplaceExisting);
            }
            catch
            {
            }
        }

        private static async Task DeleteIfExistsAsync(StorageFolder folder, string fileName)
        {
            try
            {
                StorageFile file = await folder.GetFileAsync(fileName);
                await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
            }
        }

        private static async Task DeleteRootFileIfExistsAsync(string fileName)
        {
            try
            {
                StorageFile file = await ApplicationData.Current.LocalFolder.GetFileAsync(fileName);
                await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
            }
        }

        private static async Task<string> ReadRootLogFileAsync(string fileName)
        {
            try
            {
                StorageFile file = await ApplicationData.Current.LocalFolder.GetFileAsync(fileName);
                return await FileIO.ReadTextAsync(file);
            }
            catch
            {
                return "<not available>";
            }
        }

        private static async Task<string> ReadLogFileAsync(string fileName)
        {
            try
            {
                StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                    DiagnosticsFolderName,
                    CreationCollisionOption.OpenIfExists);
                StorageFile file = await folder.GetFileAsync(fileName);
                return await FileIO.ReadTextAsync(file);
            }
            catch
            {
                return "<not available>";
            }
        }

        private void FlushTimerCallback(object state)
        {
            _ = FlushAsync("timer");
        }

        private void HealthTimerCallback(object state)
        {
            try
            {
                RuntimeDiagnosticsSnapshot snapshot = CaptureSnapshot();
                string fingerprint = snapshot.ToCompactLine();
                bool changed = !string.Equals(_lastHealthFingerprint, fingerprint, StringComparison.Ordinal);
                bool important = snapshot.IsPotentiallyStalled || !snapshot.IsServiceConnected ||
                                 snapshot.LiveIncomingQueueDepth > 0 || snapshot.OfflineIncomingQueueDepth > 0 ||
                                 snapshot.SocketNodeQueueDepth > 0;

                if (changed || important)
                {
                    _lastHealthFingerprint = fingerprint;
                    Write("health", snapshot.IsPotentiallyStalled ? "snapshot-stalled" : "snapshot", fingerprint);
                }
            }
            catch (Exception ex)
            {
                RecordException("health", "timer-failed", ex);
            }
        }

        private void TaskScheduler_UnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            RecordException("runtime", "unobserved-task-exception", e.Exception);
            try
            {
                e.SetObserved();
            }
            catch
            {
            }
        }

        private static string BuildEnvironmentLine()
        {
            try
            {
                Package package = Package.Current;
                PackageVersion version = package.Id.Version;
                return string.Format(
                    "package={0}; version={1}.{2}.{3}.{4}; architecture={5}; memory={6}/{7}MB; level={8}; category={9}",
                    package.Id.Name,
                    version.Major,
                    version.Minor,
                    version.Build,
                    version.Revision,
                    package.Id.Architecture,
                    MemoryManager.AppMemoryUsage / (1024UL * 1024UL),
                    MemoryManager.AppMemoryUsageLimit / (1024UL * 1024UL),
                    MemoryManager.AppMemoryUsageLevel,
                    DeviceCategories.CapForMobile(
                        DeviceCategories.FromAppMemoryLimit(MemoryManager.AppMemoryUsageLimit),
                        string.Equals(
                            Windows.System.Profile.AnalyticsInfo.VersionInfo.DeviceFamily,
                            "Windows.Mobile",
                            StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception ex)
            {
                return "environment-unavailable=" + ex.Message;
            }
        }

        private static string Clean(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            string cleaned = value.Replace('\r', ' ').Replace('\n', ' ').Replace('|', '/').Trim();
            return cleaned.Length <= 1200 ? cleaned : cleaned.Substring(0, 1200) + "...";
        }
    }
}
