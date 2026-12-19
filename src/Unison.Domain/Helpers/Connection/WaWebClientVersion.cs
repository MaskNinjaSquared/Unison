// =============================================================================
// WaWebClientVersion
//
// WhatsApp Web client version triplet used in the Noise ClientPayload.
// Cache format in LocalSettings: "primary,secondary,tertiary". Remote source of
// truth is Baileys src/Defaults/baileys-version.json ({"version":[a,b,c]}).
// =============================================================================
using System;

namespace Unison.Core.Helpers.Connection
{
    public static class WaWebClientVersion
    {
        /// <summary>
        /// Embedded fallback — keep in lockstep with <c>SocketConfig.Version</c>
        /// until the host always overrides from cache/fetch.
        /// </summary>
        public static readonly int[] Default = { 2, 3000, 1056491763 };

        public static string Format(int[] version)
        {
            if (version == null || version.Length != 3)
            {
                throw new ArgumentException("Version must be three ints.", nameof(version));
            }

            return version[0] + "," + version[1] + "," + version[2];
        }

        public static bool TryParse(string raw, out int[] version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string[] parts = raw.Split(',');
            if (parts.Length != 3)
            {
                return false;
            }

            var parsed = new int[3];
            for (int i = 0; i < 3; i++)
            {
                if (!int.TryParse(parts[i].Trim(), out parsed[i]))
                {
                    return false;
                }
            }

            version = parsed;
            return true;
        }

        /// <summary>Cache string → triplet; empty/invalid → <see cref="Default"/> copy.</summary>
        public static int[] Resolve(string cached)
        {
            if (TryParse(cached, out int[] version))
            {
                return version;
            }

            return (int[])Default.Clone();
        }

        public static bool Equals(int[] left, int[] right)
        {
            if (left == null || right == null || left.Length != 3 || right.Length != 3)
            {
                return false;
            }

            return left[0] == right[0] && left[1] == right[1] && left[2] == right[2];
        }

        /// <summary>
        /// Minimal parse of Baileys <c>baileys-version.json</c> without a JSON dependency.
        /// </summary>
        public static bool TryParseBaileysJson(string json, out int[] version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            int arrayStart = json.IndexOf('[');
            int arrayEnd = arrayStart >= 0 ? json.IndexOf(']', arrayStart) : -1;
            if (arrayStart < 0 || arrayEnd <= arrayStart)
            {
                return false;
            }

            string inner = json.Substring(arrayStart + 1, arrayEnd - arrayStart - 1);
            return TryParse(inner.Replace(" ", string.Empty), out version);
        }
    }
}
