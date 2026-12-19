// =============================================================================
// IncomingMessagePump
//
// Owns the live/offline decrypted queue, drain Task.Run, and current item.
// WhatsAppService only enqueues from the wire and asks for stall/reset/drain
// on health / suspend / resume — handle path goes to IMessageService.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Proto;

namespace Unison.WhatsAppClient.Messages
{
    public sealed class IncomingMessagePump :
        IIncomingPumpDrainHost,
        IHandleDecryptedMessageHost,
        IIncomingMessageEnqueueHost,
        IIncomingPumpControl
    {
        private readonly IncomingMessageQueue<IncomingDecryptedNotifyRequest> _queue =
            new IncomingMessageQueue<IncomingDecryptedNotifyRequest>(
                message => message.IsOffline,
                message => message.MessageId);

        private static readonly TimeSpan DefaultHandOffDelay = TimeSpan.FromSeconds(2);

        private readonly Func<IMessageWireIngress> _resolveMessages;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly Action _onMessageApplied;
        private readonly IIncomingIntakeJournal _intake;
        private readonly Func<Task> _flushHandedOff;
        private readonly int _handOffDelayMs;
        // Held across journal append + queue enqueue, so an empty idle queue proves every
        // appended sequence has left the pump.
        private readonly object _intakeGate = new object();
        private Timer _handOffTimer;
        private long _handedOffThrough;

        private IncomingDecryptedNotifyRequest _current;
        private long _appliedCount;

        /// <param name="intakeJournal">Write-ahead log for queued messages. Optional.</param>
        /// <param name="flushHandedOff">
        /// Makes durable whatever the pump has handed on (the pending-incoming journal) before
        /// the intake records are dropped.
        /// </param>
        /// <param name="handOffDelay">Idle time before the intake journal is trimmed.</param>
        public IncomingMessagePump(
            Func<IMessageWireIngress> resolveMessages,
            IRuntimeDiagnostics diagnostics = null,
            Action onMessageApplied = null,
            IIncomingIntakeJournal intakeJournal = null,
            Func<Task> flushHandedOff = null,
            TimeSpan? handOffDelay = null)
        {
            _resolveMessages = resolveMessages
                ?? throw new ArgumentNullException(nameof(resolveMessages));
            _diagnostics = diagnostics;
            _onMessageApplied = onMessageApplied;
            _intake = intakeJournal;
            _flushHandedOff = flushHandedOff;
            _handOffDelayMs = (int)(handOffDelay ?? DefaultHandOffDelay).TotalMilliseconds;
        }

        public long AppliedCount => Interlocked.Read(ref _appliedCount);

        public string Stage => IncomingRouteTrace.DescribeStage(_queue.Stage, _current?.RouteTrace);

        public IncomingQueueSnapshot Snapshot() => _queue.Snapshot();

        public void Enqueue(IncomingDecryptedNotifyRequest message)
        {
            if (message == null)
            {
                return;
            }

            lock (_intakeGate)
            {
                AppendIntake(message);
                _queue.Enqueue(message);
            }

            RestartIfNeeded();
        }

        /// <summary>
        /// Puts back what an earlier process journaled but never handed on. Each message goes
        /// through the pump again as offline replay; the old records are dropped only after
        /// their new copies are on disk.
        /// </summary>
        public async Task ReplayIntakeJournalAsync(
            Func<IncomingDecryptedNotifyRequest, Task<bool>> isAlreadyStored)
        {
            if (_intake == null)
            {
                return;
            }

            try
            {
                List<IncomingIntakeRecord> previous = await _intake.LoadPreviousAsync().ConfigureAwait(false);
                if (previous.Count == 0)
                {
                    return;
                }

                int replayed = 0;
                foreach (IncomingIntakeRecord record in previous.OrderBy(r => r.Timestamp))
                {
                    IncomingDecryptedNotifyRequest request = IncomingIntakeRecordMap.ToReplayRequest(record);
                    if (request == null ||
                        (isAlreadyStored != null && await isAlreadyStored(request).ConfigureAwait(false)))
                    {
                        continue;
                    }

                    Enqueue(request);
                    replayed++;
                }

                await _intake.FlushAsync().ConfigureAwait(false);
                await _intake.RemovePreviousAsync().ConfigureAwait(false);

                _diagnostics?.Write(
                    "messages",
                    "incoming-intake-replayed",
                    "replayed=" + replayed + "; skipped=" + (previous.Count - replayed));
            }
            catch (Exception ex)
            {
                _diagnostics?.RecordException("messages", "incoming-intake-replay-failed", ex);
            }
        }

        public Task FlushIntakeJournalAsync() =>
            _intake == null ? Task.CompletedTask : _intake.FlushAsync();

        private void AppendIntake(IncomingDecryptedNotifyRequest message)
        {
            if (_intake == null)
            {
                return;
            }

            try
            {
                _intake.Append(IncomingIntakeRecordMap.ToRecord(message));
            }
            catch (Exception ex)
            {
                // The message still goes into the pump; it is only less durable.
                _diagnostics?.RecordException(
                    "messages",
                    "incoming-intake-append-failed",
                    ex,
                    "id=" + (message.MessageId ?? "<none>"));
            }
        }

        private void ScheduleHandOff()
        {
            if (_intake == null)
            {
                return;
            }

            lock (_intakeGate)
            {
                if (_handOffTimer != null)
                {
                    return;
                }

                _handOffTimer = new Timer(
                    _ => _ = HandOffIdleAsync(),
                    null,
                    _handOffDelayMs,
                    Timeout.Infinite);
            }
        }

        private async Task HandOffIdleAsync()
        {
            long through;
            lock (_intakeGate)
            {
                _handOffTimer?.Dispose();
                _handOffTimer = null;

                // Busy again: the drain that empties the queue next schedules another pass.
                IncomingQueueSnapshot snapshot = _queue.Snapshot();
                if (snapshot.Running || snapshot.LiveDepth > 0 || snapshot.OfflineDepth > 0)
                {
                    return;
                }

                through = _intake.LastSequence;
            }

            if (through <= Interlocked.Read(ref _handedOffThrough))
            {
                return;
            }

            try
            {
                if (_flushHandedOff != null)
                {
                    await _flushHandedOff().ConfigureAwait(false);
                }

                await _intake.RemoveHandedOffAsync(through).ConfigureAwait(false);
                Interlocked.Exchange(ref _handedOffThrough, through);
            }
            catch (Exception ex)
            {
                _diagnostics?.RecordException(
                    "messages",
                    "incoming-intake-hand-off-failed",
                    ex,
                    "through=" + through);
            }
        }

        public void EnqueueRecoveredDecryptedMessage(
            string fromJid,
            string participant,
            string messageId,
            Message message,
            DateTime timestampUtc,
            bool isFromMe,
            string pushName)
        {
            Enqueue(
                IncomingDecryptedNotifyMap.FromPump(
                    message,
                    messageId,
                    fromJid,
                    recipientJid: null,
                    peerRecipientPn: null,
                    peerRecipientLid: null,
                    senderLid: null,
                    participant,
                    participantAltJid: null,
                    verifiedName: null,
                    pushName,
                    timestampUtc,
                    isOffline: false,
                    isFromMe));
        }

        void IIncomingMessageEnqueueHost.EnqueueRecoveredDecryptedMessage(
            string fromJid,
            string participant,
            string messageId,
            Message message,
            DateTime timestampUtc,
            bool isFromMe,
            string pushName) =>
            EnqueueRecoveredDecryptedMessage(
                fromJid,
                participant,
                messageId,
                message,
                timestampUtc,
                isFromMe,
                pushName);

        public void RestartIfNeeded()
        {
            int generation;
            if (!_queue.TryStart(
                    started => Task.Run(() => IncomingPumpDrainDispatch.RunAsync(this, started)),
                    DateTime.UtcNow,
                    out generation))
            {
                return;
            }

            _diagnostics?.Write(
                "messages",
                "incoming-pump-start",
                "generation=" + generation);
        }

        public void Reset(string reason, bool requeueCurrent)
        {
            IncomingQueueReset reset = _queue.Reset(reason, requeueCurrent, DateTime.UtcNow);

            _diagnostics?.Write(
                "messages",
                "incoming-pump-reset",
                "reason=" + reason + "; generation=" + reset.Generation +
                "; requeued=" + requeueCurrent + "; qLive=" + reset.LiveDepth +
                "; qOffline=" + reset.OfflineDepth);
        }

        public bool IsStalled(TimeSpan limit) =>
            _queue.IsStalled(limit, DateTime.UtcNow);

        public async Task WaitForDrainAsync(int timeoutMs)
        {
            Task pump = _queue.PumpTask;
            if (pump.IsCompleted)
            {
                return;
            }

            await Task.WhenAny(pump, Task.Delay(timeoutMs)).ConfigureAwait(false);
        }

        // --- IIncomingPumpDrainHost ----------------------------------------

        int IIncomingPumpDrainHost.LiveTimeoutMilliseconds =>
            IncomingPumpDrainDispatch.DefaultLiveTimeoutMilliseconds;

        int IIncomingPumpDrainHost.RouteSlowWarnMilliseconds =>
            IncomingPumpDrainDispatch.DefaultRouteSlowWarnMilliseconds;

        bool IIncomingPumpDrainHost.TryTakeNext(int generation, DateTime utcNow)
        {
            IncomingDecryptedNotifyRequest next;
            if (!_queue.TryTakeNext(generation, utcNow, out next))
            {
                _current = null;
                ScheduleHandOff();
                return false;
            }

            _current = next;
            return true;
        }

        bool IIncomingPumpDrainHost.IsDrainGenerationCurrent(int generation) =>
            _queue.IsCurrentGeneration(generation);

        bool IIncomingPumpDrainHost.IsCurrentOffline =>
            _current != null && _current.IsOffline;

        string IIncomingPumpDrainHost.CurrentMessageId =>
            _current?.MessageId;

        string IIncomingPumpDrainHost.CurrentStage => Stage;

        Task IIncomingPumpDrainHost.HandleCurrentAsync() =>
            HandleDecryptedMessageDispatch.RunAsync(this, _current);

        bool IIncomingPumpDrainHost.ShouldRetryTimedOutCurrent() =>
            _queue.ShouldRetryTimedOut(_current);

        void IIncomingPumpDrainHost.ResetPump(string reason, bool requeueCurrent) =>
            Reset(reason, requeueCurrent);

        void IIncomingPumpDrainHost.RestartPumpIfNeeded() =>
            RestartIfNeeded();

        void IIncomingPumpDrainHost.ForgetTimeoutCurrent() =>
            _queue.ForgetTimeout(_current);

        void IIncomingPumpDrainHost.FinishCurrent(int generation, DateTime utcNow)
        {
            _queue.Finish(generation, _current, utcNow);
            _current = null;
        }

        void IIncomingPumpDrainHost.NotifyMessageApplied()
        {
            Interlocked.Increment(ref _appliedCount);
            Interlocked.Exchange(
                ref _lastAppliedUtcTicks,
                DateTime.UtcNow.Ticks);
            _onMessageApplied?.Invoke();
        }

        private long _lastAppliedUtcTicks;

        public long LastAppliedUtcTicks =>
            Interlocked.Read(ref _lastAppliedUtcTicks);

        void IIncomingPumpDrainHost.LogLiveTimeout(
            string messageId,
            string stage,
            int timeoutMs) =>
            _diagnostics?.Write(
                "messages",
                "incoming-message-timeout",
                "id=" + (messageId ?? "<none>") +
                "; stage=" + stage +
                "; timeoutMs=" + timeoutMs);

        void IIncomingPumpDrainHost.LogRouteSlow(
            string messageId,
            string stage,
            int elapsedMs) =>
            _diagnostics?.Write(
                "messages",
                "route-slow",
                "id=" + (messageId ?? "<none>") +
                "; stage=" + stage +
                "; elapsedMs=" + elapsedMs);

        void IIncomingPumpDrainHost.ObserveLateHandleFault(Task handleTask, string messageId)
        {
            if (handleTask == null)
            {
                return;
            }

            _ = handleTask.ContinueWith(
                t =>
                {
                    if (t.IsFaulted)
                    {
                        _diagnostics?.RecordException(
                            "messages",
                            "late-message-fault",
                            t.Exception,
                            "id=" + (messageId ?? "<none>"));
                    }
                },
                TaskScheduler.Default);
        }

        void IIncomingPumpDrainHost.LogPumpError(
            Exception ex,
            string messageId,
            bool offline,
            string stage)
        {
            Debug.WriteLine("[IncomingMessagePump] error: " + (ex != null ? ex.Message : string.Empty));
            _diagnostics?.RecordException(
                "messages",
                "incoming-pump-error",
                ex,
                "offline=" + offline +
                "; id=" + (messageId ?? "<none>") +
                "; stage=" + stage);
        }

        // --- IHandleDecryptedMessageHost -----------------------------------

        void IHandleDecryptedMessageHost.SetIncomingMessagePumpStage(
            string stage,
            IncomingDecryptedNotifyRequest request) =>
            _queue.SetStage(stage, request, DateTime.UtcNow);

        void IHandleDecryptedMessageHost.LogLiveInboundHandle(
            IncomingDecryptedNotifyRequest request) =>
            Debug.WriteLine(
                "[IncomingMessagePump] HandleDecrypted from " + request.FromJid +
                ", participant=" + request.ParticipantJid +
                ", id=" + request.MessageId);

        bool IHandleDecryptedMessageHost.HasMessageFacade =>
            _resolveMessages() != null;

        void IHandleDecryptedMessageHost.WriteMessageFacadeMissing(string messageId)
        {
            Debug.WriteLine("[IncomingMessagePump] Dropping inbound: MessageFacade is not attached.");
            _diagnostics?.Write(
                "messages",
                "message-facade-missing",
                "messageId=" + (messageId ?? string.Empty));
        }

        Task IHandleDecryptedMessageHost.NotifyIncomingDecryptedAsync(
            IncomingDecryptedNotifyRequest request)
        {
            IMessageWireIngress messages = _resolveMessages();
            if (messages == null)
            {
                return Task.CompletedTask;
            }

            return messages.NotifyIncomingDecryptedAsync(request);
        }

        void IHandleDecryptedMessageHost.LogHandleDecryptedError(
            Exception error,
            IncomingDecryptedNotifyRequest request) =>
            Debug.WriteLine(
                "[IncomingMessagePump] HandleDecrypted error: " +
                (error != null ? error.Message : string.Empty));

        void IHandleDecryptedMessageHost.RecordHandleDecryptedFailed(
            Exception error,
            IncomingDecryptedNotifyRequest request) =>
            _diagnostics?.RecordException(
                "messages",
                "handle-decrypted-failed",
                error,
                "id=" + (request?.MessageId ?? "<none>") + "; stage=" + _queue.Stage);

        string IHandleDecryptedMessageHost.IncomingPumpStage => _queue.Stage;
    }
}
