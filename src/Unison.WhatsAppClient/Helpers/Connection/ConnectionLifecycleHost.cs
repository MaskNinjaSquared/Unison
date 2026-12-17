// =============================================================================
// ConnectionLifecycleHost
//
// Suspend / shutdown side effects: incoming pump drain and reset, health stop,
// background work cancel, socket teardown and the persist tail budget.
// Orchestration lives in ConnectionLifecycle.
// =============================================================================
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Messages;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class ConnectionLifecycleHost : IConnectionLifecycleHost
    {
        private readonly ConnectionSlot<IWhatsAppSocket> _socketSlot;
        private readonly ConnectionSessionFlags _sessionFlags;
        private readonly ConnectionHealthHost _health;
        private readonly IncomingMessagePump _incomingPump;
        private readonly IMessageStore _messageStore;
        private readonly ChatCatalogPersistenceHost _catalogPersistence;
        private readonly HistoryCatchUpHost _historyCatchUp;
        private readonly StartupMaintenanceHost _startupHost;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly Func<IContactService> _contacts;
        private readonly Func<IDeferredAvatarResolution> _deferredAvatars;
        private readonly Action<string> _publishStatus;

        public ConnectionLifecycleHost(
            ConnectionSlot<IWhatsAppSocket> socketSlot,
            ConnectionSessionFlags sessionFlags,
            ConnectionHealthHost health,
            IncomingMessagePump incomingPump,
            IMessageStore messageStore,
            ChatCatalogPersistenceHost catalogPersistence,
            HistoryCatchUpHost historyCatchUp,
            StartupMaintenanceHost startupHost,
            IRuntimeDiagnostics diagnostics,
            Func<IContactService> contacts,
            Func<IDeferredAvatarResolution> deferredAvatars,
            Action<string> publishStatus)
        {
            _socketSlot = socketSlot ?? throw new ArgumentNullException(nameof(socketSlot));
            _sessionFlags = sessionFlags ?? throw new ArgumentNullException(nameof(sessionFlags));
            _health = health ?? throw new ArgumentNullException(nameof(health));
            _incomingPump = incomingPump ?? throw new ArgumentNullException(nameof(incomingPump));
            _messageStore = messageStore ?? throw new ArgumentNullException(nameof(messageStore));
            _catalogPersistence = catalogPersistence ?? throw new ArgumentNullException(nameof(catalogPersistence));
            _historyCatchUp = historyCatchUp ?? throw new ArgumentNullException(nameof(historyCatchUp));
            _startupHost = startupHost ?? throw new ArgumentNullException(nameof(startupHost));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _contacts = contacts ?? throw new ArgumentNullException(nameof(contacts));
            _deferredAvatars = deferredAvatars ?? throw new ArgumentNullException(nameof(deferredAvatars));
            _publishStatus = publishStatus ?? throw new ArgumentNullException(nameof(publishStatus));
        }

        public Task PrepareForSuspendAsync() => ConnectionLifecycle.PrepareForSuspendAsync(this);

        public Task ShutdownAsync(bool persist) => ConnectionLifecycle.ShutdownAsync(this, persist);

        async Task IConnectionLifecycleHost.FlushIncomingJournalForSuspendAsync()
        {
            await _incomingPump.FlushIntakeJournalAsync().ConfigureAwait(false);
            await _messageStore.FlushPendingIncomingJournalAsync().ConfigureAwait(false);
        }

        void IConnectionLifecycleHost.WriteLifecycleJournal(string eventName, string detail) =>
            _diagnostics.Write("lifecycle", eventName, detail);

        void IConnectionLifecycleHost.RecordLifecycleException(string eventName, Exception error)
        {
            if (string.Equals(eventName, "shutdown-disconnect-failed", StringComparison.Ordinal))
            {
                Debug.WriteLine(
                    "[WhatsAppService] Shutdown disconnect failed: " +
                    (error != null ? error.Message : string.Empty));
                return;
            }

            _diagnostics.RecordException("lifecycle", eventName, error);
        }

        void IConnectionLifecycleHost.BeginShutdownLatch()
        {
            _sessionFlags.MarkForceFreshConnectOnResume();
            _sessionFlags.SuppressReconnect = true;
        }

        void IConnectionLifecycleHost.StopHealthMonitor(string reason) => _health.Stop(reason);

        void IConnectionLifecycleHost.CancelBackgroundWorkForShutdown()
        {
            _contacts()?.CancelBackgroundResolution();
            _startupHost.CancelPostSync();
            _historyCatchUp.CancelHydrationDayRetry();
            _deferredAvatars()?.Cancel();
            _contacts()?.CancelAliasFollowUp();
            _catalogPersistence.OfflineReplayFlush?.ClearTimer();
        }

        void IConnectionLifecycleHost.ResetPersistScheduler() =>
            _catalogPersistence.ResetPersistScheduler();

        Task IConnectionLifecycleHost.WaitForIncomingQueueDrainAsync(int timeoutMs) =>
            _incomingPump.WaitForDrainAsync(timeoutMs);

        void IConnectionLifecycleHost.DisconnectAndDisposeSocket()
        {
            var socket = _socketSlot.Current;
            _socketSlot.Current = null;
            if (socket != null)
            {
                socket.Disconnect();
                socket.Dispose();
            }
        }

        void IConnectionLifecycleHost.PublishSuspended() => _publishStatus("suspended");

        void IConnectionLifecycleHost.ResetIncomingPumpForSuspend() =>
            _incomingPump.Reset("suspend", requeueCurrent: true);

        async Task IConnectionLifecycleHost.PersistSuspendTailWithBudgetAsync(int budgetMs)
        {
            var persistTail = _catalogPersistence.PersistSuspendTailAsync();
            var completed = await Task.WhenAny(persistTail, Task.Delay(budgetMs)).ConfigureAwait(false);
            if (completed == persistTail)
            {
                await persistTail.ConfigureAwait(false);
                _diagnostics.Write(
                    "lifecycle",
                    "suspend-persist-tail-complete");
            }
            else
            {
                _diagnostics.Write(
                    "lifecycle",
                    "suspend-persist-tail-deferred",
                    "milliseconds=" + budgetMs + "; journal=durable");
            }
        }
    }
}
