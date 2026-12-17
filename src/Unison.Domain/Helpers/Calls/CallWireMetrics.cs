// =============================================================================
// CallWireMetrics
//
// Normalizes call terminate duration and stanza "t" stamps from the wire.
// Duration is specified in seconds (WACRG SIG-14); some peers still emit ms.
// Stanza "t" is Unix seconds (Baileys: attrs.t * 1000); 13-digit values are ms.
// =============================================================================
using System;

namespace Unison.Core.Helpers.Calls
{
    public static class CallWireMetrics
    {
        /// <summary>
        /// Interactive calls rarely exceed this; larger values treated as milliseconds
        /// when dividing by 1000 yields a plausible second count.
        /// </summary>
        public const int MaxPlausibleCallSeconds = 12 * 3600;

        /// <summary>
        /// Unix ms threshold (~2001-09-09): values at or above this are milliseconds.
        /// </summary>
        public const long UnixMillisecondsFloor = 1_000_000_000_000L;

        public static int NormalizeDurationSeconds(long raw)
        {
            if (raw <= 0 || raw > int.MaxValue)
            {
                return 0;
            }

            if (raw > MaxPlausibleCallSeconds)
            {
                long asSeconds = raw / 1000L;
                if (asSeconds > 0 && asSeconds <= MaxPlausibleCallSeconds)
                {
                    return (int)asSeconds;
                }

                return MaxPlausibleCallSeconds;
            }

            return (int)raw;
        }

        public static DateTime TimestampUtcFromUnix(long unix, DateTime fallbackUtc)
        {
            if (unix <= 0)
            {
                return fallbackUtc;
            }

            try
            {
                return unix >= UnixMillisecondsFloor
                    ? DateTimeOffset.FromUnixTimeMilliseconds(unix).UtcDateTime
                    : DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
            }
            catch
            {
                return fallbackUtc;
            }
        }
    }
}
