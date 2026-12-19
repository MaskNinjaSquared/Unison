// =============================================================================
// ForegroundAliveHeartbeat
//
// LocalSettings stamp so the TimeTrigger can tell keep-alive / in-process socket
// from a dead or fully suspended process. Linked into Background as internal
// (string IsAlive only — ILocalSettings helpers are Domain/UWP).
// =============================================================================
using System;
using System.Globalization;
#if NETSTANDARD
using Unison.Core.Constants;
using Unison.Core.Contracts;
#endif

namespace Unison.Core.Helpers.Background
{
    /// <summary>UTC heartbeat written by the UWP process while it still holds the WA socket.</summary>
#if NETSTANDARD
    public
#else
    internal
#endif
    static class ForegroundAliveHeartbeat
    {
        /// <summary>Aligned with BrokerInterprocessLock stale (~75s) plus a small margin.</summary>
        public const int GraceSeconds = 90;

#if NETSTANDARD
        public static void Touch(ILocalSettings settings)
        {
            if (settings == null)
            {
                return;
            }

            settings.Set(
                LocalSettingsConstants.ForegroundAliveUtc,
                DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        public static void Clear(ILocalSettings settings)
        {
            if (settings == null)
            {
                return;
            }

            settings.Set(LocalSettingsConstants.ForegroundAliveUtc, string.Empty);
        }

        public static bool IsAlive(ILocalSettings settings, DateTime nowUtc)
        {
            if (settings == null)
            {
                return false;
            }

            return IsAlive(
                settings.Get<string>(LocalSettingsConstants.ForegroundAliveUtc),
                nowUtc,
                GraceSeconds);
        }
#endif

        public static bool IsAlive(string lastAliveUtcIso, DateTime nowUtc, int graceSeconds)
        {
            if (string.IsNullOrWhiteSpace(lastAliveUtcIso) || graceSeconds < 0)
            {
                return false;
            }

            DateTime stamped;
            if (!DateTime.TryParse(
                    lastAliveUtcIso,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out stamped))
            {
                return false;
            }

            if (stamped.Kind == DateTimeKind.Unspecified)
            {
                stamped = DateTime.SpecifyKind(stamped, DateTimeKind.Utc);
            }
            else
            {
                stamped = stamped.ToUniversalTime();
            }

            DateTime now = nowUtc.Kind == DateTimeKind.Utc
                ? nowUtc
                : nowUtc.ToUniversalTime();

            return now - stamped <= TimeSpan.FromSeconds(graceSeconds);
        }
    }
}
