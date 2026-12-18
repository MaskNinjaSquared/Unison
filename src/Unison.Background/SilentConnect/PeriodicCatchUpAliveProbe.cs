// =============================================================================
// PeriodicCatchUpAliveProbe
//
// Background-local copy of ForegroundAliveHeartbeat.IsAlive — do not link the
// Domain type into the winmd (CS0433 with Unison.Domain in the UWP app).
// =============================================================================
using System;
using System.Globalization;

namespace Unison.Background
{
    internal static class PeriodicCatchUpAliveProbe
    {
        public const int GraceSeconds = 90;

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
