// =============================================================================
// WhatsAppPeriodicCatchUpTask
//
// Spike C TimeTrigger (≥15 min):
// - Keep-alive / process alive → early return (in-process socket already updates).
// - Broker owns socket → early return.
// - AllSockets still has managed socket → drain signal via pending (FG reclaim→SQLite).
// - Else StartSilentConnect → pending until Socket-in-BG login lands (C2 connect);
//   foreground EnsureConnected + FULL history applies journal/history into SQLite.
// =============================================================================
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Unison.Core.Helpers.Background;
using Windows.ApplicationModel.Background;
using Windows.Networking.Sockets;
using Windows.Storage;

namespace Unison.Background
{
    public sealed class WhatsAppPeriodicCatchUpTask : IBackgroundTask
    {
        private const string AuthContainerName = "WhatsAppAuth";
        private const string AuthStateKey = "auth_state";

        public async void Run(IBackgroundTaskInstance taskInstance)
        {
            BackgroundTaskDeferral deferral = taskInstance?.GetDeferral();
            try
            {
                await RunCoreAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await BrokerLog.AppendAsync(
                    "periodic-catch-up",
                    "tick-failed: " + ex.Message).ConfigureAwait(false);
            }
            finally
            {
                deferral?.Complete();
            }
        }

        private static async Task RunCoreAsync()
        {
            DateTime nowUtc = DateTime.UtcNow;
            string tickUtc = nowUtc.ToString("O", CultureInfo.InvariantCulture);
            WriteLocalSetting(
                SocketBrokerConstants.PeriodicCatchUpLastTickUtcKey,
                tickUtc);

            bool hasSession = HasRegisteredSession();
            BrokerOwnershipState ownership = null;
            try
            {
                ownership = await BrokerOwnershipStore.LoadAsync().ConfigureAwait(false);
            }
            catch
            {
            }

            bool brokerOwns = ownership != null &&
                              PeriodicCatchUpDecision.IsBrokerOwner(ownership.Owner);
            bool socketRegistered = BrokerSocketStillRegistered(ownership);
            bool keepAliveEnabled = ReadBoolSetting(
                SocketBrokerConstants.LocationKeepAliveEnabledKey);
            bool processAlive = PeriodicCatchUpAliveProbe.IsAlive(
                ReadStringSetting(SocketBrokerConstants.ForegroundAliveUtcKey),
                nowUtc,
                PeriodicCatchUpAliveProbe.GraceSeconds);
            bool keepAliveProcessAlive = keepAliveEnabled && processAlive;
            bool alreadyPending = ReadBoolSetting(
                SocketBrokerConstants.PeriodicCatchUpPendingKey);

            PeriodicCatchUpTickAction action = PeriodicCatchUpDecision.Decide(
                hasSession,
                brokerOwns,
                keepAliveProcessAlive,
                socketRegistered,
                alreadyPending);

            await BrokerLog.AppendAsync(
                "periodic-catch-up",
                "tick action=" + action +
                "; session=" + hasSession +
                "; brokerOwns=" + brokerOwns +
                "; keepAlive=" + keepAliveEnabled +
                "; processAlive=" + processAlive +
                "; socketRegistered=" + socketRegistered +
                "; pending=" + alreadyPending).ConfigureAwait(false);

            if (action == PeriodicCatchUpTickAction.SkipNoSession ||
                action == PeriodicCatchUpTickAction.SkipBrokerOwnsSocket ||
                action == PeriodicCatchUpTickAction.SkipKeepAliveAlive ||
                action == PeriodicCatchUpTickAction.SkipAlreadyPending)
            {
                return;
            }

            if (action == PeriodicCatchUpTickAction.StartSilentConnect)
            {
                bool connected = await PeriodicSilentConnect
                    .TryConnectAsync(CancellationToken.None)
                    .ConfigureAwait(false);
                await BrokerLog.AppendAsync(
                    "periodic-catch-up",
                    "silent-connect-result ok=" + connected).ConfigureAwait(false);
            }

            // Always mark pending so open → EnsureConnected + FULL history → SQLite
            // (Background never writes SQLite; journal frames are best-effort).
            WriteLocalSetting(SocketBrokerConstants.PeriodicCatchUpPendingKey, true);
            await BrokerLog.AppendAsync(
                "periodic-catch-up",
                "pending-set reason=" + action + " utc=" + tickUtc).ConfigureAwait(false);
        }

        private static bool BrokerSocketStillRegistered(BrokerOwnershipState ownership)
        {
            try
            {
                if (ownership != null &&
                    BrokerOwnershipStore.IsManagedSocketId(ownership.SocketId) &&
                    SocketActivityInformation.AllSockets.ContainsKey(ownership.SocketId))
                {
                    return true;
                }

                return SocketActivityInformation.AllSockets.Keys.Any(
                    BrokerOwnershipStore.IsManagedSocketId);
            }
            catch
            {
                return false;
            }
        }

        private static bool HasRegisteredSession()
        {
            try
            {
                ApplicationDataContainer root =
                    ApplicationData.Current.LocalSettings;
                if (!root.Containers.ContainsKey(AuthContainerName))
                {
                    return false;
                }

                object raw =
                    root.Containers[AuthContainerName].Values[AuthStateKey];
                string json = raw as string;
                if (string.IsNullOrWhiteSpace(json))
                {
                    return false;
                }

                var probe = JsonConvert.DeserializeObject<AuthSessionProbe>(json);
                return probe != null &&
                       probe.Registered &&
                       !string.IsNullOrWhiteSpace(probe.MeId);
            }
            catch
            {
                return false;
            }
        }

        private static bool ReadBoolSetting(string key)
        {
            try
            {
                object raw = ApplicationData.Current.LocalSettings.Values[key];
                if (raw is bool b)
                {
                    return b;
                }

                if (raw == null)
                {
                    return false;
                }

                bool parsed;
                return bool.TryParse(
                           Convert.ToString(raw, CultureInfo.InvariantCulture),
                           out parsed) &&
                       parsed;
            }
            catch
            {
                return false;
            }
        }

        private static string ReadStringSetting(string key)
        {
            try
            {
                object raw = ApplicationData.Current.LocalSettings.Values[key];
                return raw as string ?? Convert.ToString(raw, CultureInfo.InvariantCulture) ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void WriteLocalSetting(string key, object value)
        {
            try
            {
                ApplicationData.Current.LocalSettings.Values[key] = value;
            }
            catch
            {
            }
        }

        private sealed class AuthSessionProbe
        {
            public bool Registered { get; set; }
            public string MeId { get; set; }
        }
    }
}
