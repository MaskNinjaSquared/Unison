// =============================================================================
// PeriodicSilentConnect
//
// Spike C2: short WhatsApp MD login from the TimeTrigger when the process is
// dead / fully suspended. Raw frames are journaled; SQLite is never written
// here — MarkPending so open → FULL history fills gaps. Architecture exception:
// Background references Unison.Socket.
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Baileys.Client;
using Unison.Socket.Session;

namespace Unison.Background
{
    internal static class PeriodicSilentConnect
    {
        private static readonly TimeSpan OverallBudget = TimeSpan.FromSeconds(22);
        private static readonly TimeSpan HoldAfterOpen = TimeSpan.FromSeconds(8);

        /// <summary>
        /// True when handshake completed (and optional brief hold finished).
        /// Always journals raw frames while connected. Caller should MarkPending
        /// so the foreground applies history into SQLite.
        /// </summary>
        public static async Task<bool> TryConnectAsync(CancellationToken cancellationToken)
        {
            BrokerInterprocessLease lease = null;
            BackgroundMessageWebSocketTransport transport = null;
            WhatsAppSession session = null;
            int framesJournaled = 0;

            try
            {
                lease = await BrokerInterprocessLock.AcquireAsync(
                    "periodic-silent-connect",
                    TimeSpan.FromSeconds(3),
                    cancellationToken).ConfigureAwait(false);
                if (lease == null)
                {
                    await BrokerLog.AppendAsync(
                        "silent-connect",
                        "skipped reason=lock-timeout").ConfigureAwait(false);
                    return false;
                }

                AuthState auth = await BackgroundAuthLoader.TryLoadRegisteredAsync()
                    .ConfigureAwait(false);
                if (auth == null)
                {
                    await BrokerLog.AppendAsync(
                        "silent-connect",
                        "skipped reason=no-auth").ConfigureAwait(false);
                    return false;
                }

                transport = new BackgroundMessageWebSocketTransport();
                transport.RawFrameReceived += async payload =>
                {
                    if (payload == null || payload.Length == 0)
                    {
                        return;
                    }

                    try
                    {
                        await BrokerFrameJournal.EnqueueAsync(payload).ConfigureAwait(false);
                        Interlocked.Increment(ref framesJournaled);
                    }
                    catch (Exception ex)
                    {
                        await BrokerLog.AppendAsync(
                            "silent-connect",
                            "journal-failed: " + ex.Message).ConfigureAwait(false);
                    }
                };

                var config = new SocketConfig
                {
                    ConnectTimeout = TimeSpan.FromSeconds(15)
                };

                session = new WhatsAppSession(transport, auth, config, new BrokerSocketLog());
                var opened = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                session.Opened += () =>
                {
                    opened.TrySetResult(true);
                    return Task.CompletedTask;
                };

                using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    budget.CancelAfter(OverallBudget);

                    await BrokerLog.AppendAsync(
                        "silent-connect",
                        "connect-start").ConfigureAwait(false);

                    await session.ConnectAsync(budget.Token).ConfigureAwait(false);

                    Task openWait = opened.Task;
                    Task delay = Task.Delay(HoldAfterOpen, budget.Token);
                    Task winner = await Task.WhenAny(openWait, delay).ConfigureAwait(false);
                    if (ReferenceEquals(winner, openWait))
                    {
                        // Brief hold so offline frames can land into the journal.
                        try
                        {
                            await Task.Delay(HoldAfterOpen, budget.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }

                    await BrokerLog.AppendAsync(
                        "silent-connect",
                        "connect-ok framesJournaled=" + framesJournaled +
                        "; opened=" + opened.Task.IsCompleted).ConfigureAwait(false);
                }

                return true;
            }
            catch (Exception ex)
            {
                await BrokerLog.AppendAsync(
                    "silent-connect",
                    "connect-failed: " + ex.GetType().Name + " " + ex.Message)
                    .ConfigureAwait(false);
                return false;
            }
            finally
            {
                try
                {
                    if (session != null)
                    {
                        await session.CloseAsync().ConfigureAwait(false);
                    }
                }
                catch
                {
                }

                try
                {
                    session?.Dispose();
                }
                catch
                {
                }

                try
                {
                    transport?.Dispose();
                }
                catch
                {
                }

                try
                {
                    if (lease != null)
                    {
                        await lease.ReleaseAsync().ConfigureAwait(false);
                    }
                }
                catch
                {
                }
            }
        }

        private sealed class BrokerSocketLog : Unison.Socket.Abstractions.ISocketLog
        {
            public void Trace(string message)
            {
            }

            public void Debug(string message)
            {
            }

            public void Info(string message)
            {
                _ = BrokerLog.AppendAsync("silent-connect", message ?? string.Empty);
            }

            public void Warn(string message, Exception error = null)
            {
                _ = BrokerLog.AppendAsync(
                    "silent-connect",
                    "warn " + (message ?? string.Empty) +
                    (error == null ? string.Empty : (" " + error.Message)));
            }

            public void Error(string message, Exception error = null)
            {
                _ = BrokerLog.AppendAsync(
                    "silent-connect",
                    "error " + (message ?? string.Empty) +
                    (error == null ? string.Empty : (" " + error.Message)));
            }
        }
    }
}
