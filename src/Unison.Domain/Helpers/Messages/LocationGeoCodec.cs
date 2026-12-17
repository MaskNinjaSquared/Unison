// =============================================================================
// LocationGeoCodec
//
// Persist lat/lng on history MediaUrl (same column reuse as contact JID) and
// build a bingmaps: URI for Windows Maps.
// =============================================================================
using System;
using System.Globalization;

namespace Unison.Core.Helpers
{
    /// <summary>Encode / decode location coordinates for SQLite media columns and Maps URIs.</summary>
    public static class LocationGeoCodec
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Stores as <c>lat,lng</c> (invariant) on <c>MediaUrl</c>.</summary>
        public static string Encode(double latitude, double longitude) =>
            FormatCoord(latitude) + "," + FormatCoord(longitude);

        public static bool TryParse(string mediaUrl, out double latitude, out double longitude)
        {
            latitude = 0;
            longitude = 0;
            if (string.IsNullOrWhiteSpace(mediaUrl))
            {
                return false;
            }

            string[] parts = mediaUrl.Trim().Split(new[] { ',' }, 2);
            if (parts.Length != 2)
            {
                return false;
            }

            return double.TryParse(parts[0], NumberStyles.Float, Inv, out latitude) &&
                   double.TryParse(parts[1], NumberStyles.Float, Inv, out longitude);
        }

        /// <summary>
        /// Windows Maps URI centered on the pin (<c>bingmaps:?cp=lat~lng&amp;lvl=16</c>).
        /// Optional place name becomes a named collection point.
        /// </summary>
        public static string ToBingMapsUri(double latitude, double longitude, string name = null)
        {
            string lat = FormatCoord(latitude);
            string lng = FormatCoord(longitude);
            string cp = lat + "~" + lng;
            if (string.IsNullOrWhiteSpace(name))
            {
                return "bingmaps:?cp=" + cp + "&lvl=16";
            }

            string point =
                "point." + lat + "_" + lng + "_" +
                Uri.EscapeDataString(name.Trim().Replace(' ', '_'));
            return "bingmaps:?cp=" + cp + "&lvl=16&collection=" + point;
        }

        private static string FormatCoord(double value) =>
            value.ToString("0.######", Inv);
    }
}
