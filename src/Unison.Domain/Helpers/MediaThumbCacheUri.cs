using System;

namespace Unison.Core.Helpers
{
    /// <summary>Protocol thumbs live under MediaCache as <c>*_thumb</c> files.</summary>
    public static class MediaThumbCacheUri
    {
        /// <summary>True when a local URI points at a protocol thumb cache file (not full media).</summary>
        public static bool Matches(string uri)
        {
            if (string.IsNullOrWhiteSpace(uri))
            {
                return false;
            }

            return uri.IndexOf("_thumb.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   uri.EndsWith("_thumb", StringComparison.OrdinalIgnoreCase);
        }
    }
}
