// =============================================================================
// WhatsAppPeriodicCatchUpTask
//
// Spike C1: TimeTrigger (≥15 min) wakeup. Background cannot open a full MD login
// (no Socket/transport in the winmd). When the broker is not holding the socket
// and a linked session exists, set PeriodicCatchUpPending so the foreground
// EnsureConnected + FULL history on the next resume/launch. C2 (silent login in
// BG) needs an architecture exception later.
// =============================================================================
using System;
using System.Globalization;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Unison.Core.Helpers.Background;
using Windows.ApplicationModel.Background;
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
            string tickUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            WriteLocalSetting(
                SocketBrokerConstants.PeriodicCatchUpLastTickUtcKey,
                tickUtc);

            bool hasSession = HasRegisteredSession();
            bool brokerOwns = await BrokerOwnsSocketAsync().ConfigureAwait(false);
            bool alreadyPending = ReadBoolSetting(
                SocketBrokerConstants.PeriodicCatchUpPendingKey);

            PeriodicCatchUpTickAction action = PeriodicCatchUpDecision.Decide(
                hasSession,
                brokerOwns,
                alreadyPending);

            await BrokerLog.AppendAsync(
                "periodic-catch-up",
                "tick action=" + action +
                "; session=" + hasSession +
                "; brokerOwns=" + brokerOwns +
                "; pending=" + alreadyPending).ConfigureAwait(false);

            if (action != PeriodicCatchUpTickAction.MarkPending)
            {
                return;
            }

            WriteLocalSetting(SocketBrokerConstants.PeriodicCatchUpPendingKey, true);
            await BrokerLog.AppendAsync(
                "periodic-catch-up",
                "pending-set utc=" + tickUtc).ConfigureAwait(false);
        }

        private static async Task<bool> BrokerOwnsSocketAsync()
        {
            try
            {
                BrokerOwnershipState state = await BrokerOwnershipStore.LoadAsync()
                    .ConfigureAwait(false);
                if (state == null)
                {
                    return false;
                }

                return PeriodicCatchUpDecision.IsBrokerOwner(state.Owner);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Lightweight peek of AuthStore JSON — Registered + MeId means linked session.
        /// Same shape as BackgroundNotification.HasRegisteredSession.
        /// </summary>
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
