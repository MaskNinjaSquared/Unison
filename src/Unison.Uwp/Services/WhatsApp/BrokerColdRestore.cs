// =============================================================================
// BrokerColdRestore
//
// Cold launch after Windows ended the process while the broker held the socket:
// adopt that socket instead of a new handshake. SocketBridge reports it only
// after the server answered a ping; anything else falls through to a fresh
// connect. See docs/wiki/Background-Broker.md § Cold restore.
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Uwp.Client;
using Unison.Uwp.Transport;

namespace Unison.Uwp.Services.WhatsApp
{
    public sealed class BrokerColdRestore
    {
        private static readonly TimeSpan CandidateBudget = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan LivenessTimeout = TimeSpan.FromSeconds(5);

        private readonly ILocalSettings _settings;
        private readonly IRuntimeDiagnostics _diagnostics;
        private int _attempted;

        public BrokerColdRestore(ILocalSettings settings, IRuntimeDiagnostics diagnostics)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        }

        /// <summary>
        /// True when <paramref name="bridge"/> now runs on the adopted socket. Only the first
        /// connect of the process tries: later connects never follow a process death.
        /// </summary>
        public async Task<bool> TryResumeAsync(SocketBridge bridge)
        {
            if (bridge == null ||
                !_settings.Get<bool>(LocalSettingsConstants.BrokerColdRestoreEnabled) ||
                Interlocked.Exchange(ref _attempted, 1) != 0)
            {
                return false;
            }

            StreamSocketWebSocketTransport.ColdRestoreCandidate candidate = await FindCandidateAsync();
            if (candidate == null || !candidate.IsCandidate || candidate.Snapshot?.State == null)
            {
                return false;
            }

            bool resumed = await bridge.TryResumeFromBrokerAsync(
                new StreamSocketWebSocketTransport(candidate.SocketId),
                candidate.Snapshot.State,
                LivenessTimeout);
            _diagnostics.Write(
                "socket-broker",
                "cold-restore-result",
                "resumed=" + resumed + "; socketId=" + candidate.SocketId);
            return resumed;
        }

        private async Task<StreamSocketWebSocketTransport.ColdRestoreCandidate> FindCandidateAsync()
        {
            try
            {
                Task<StreamSocketWebSocketTransport.ColdRestoreCandidate> find =
                    Task.Run(StreamSocketWebSocketTransport.FindColdRestoreCandidateAsync);
                Task winner = await Task.WhenAny(find, Task.Delay(CandidateBudget));
                if (!ReferenceEquals(winner, find))
                {
                    _diagnostics.Write(
                        "socket-broker",
                        "cold-restore-gate-timeout",
                        "budgetMs=" + (int)CandidateBudget.TotalMilliseconds);
                    return null;
                }

                StreamSocketWebSocketTransport.ColdRestoreCandidate candidate = await find;
                _diagnostics.Write("socket-broker", "cold-restore-gate", candidate.Describe());
                return candidate;
            }
            catch (Exception ex)
            {
                _diagnostics.Write("socket-broker", "cold-restore-gate-failed", ex.Message);
                return null;
            }
        }
    }
}
