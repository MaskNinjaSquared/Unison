// =============================================================================
// StatusVideoLimits
//
// Caps for a video Status. This client neither trims nor transcodes, so a clip
// over a cap is refused rather than shortened. The picker checks the caps
// before reading the file (no 500 MB buffer on a phone); the Status list
// checks them again to pick the dialog.
// =============================================================================
using Unison.Core.Models;

namespace Unison.Core.Helpers
{
    public static class StatusVideoLimits
    {
        public const int MaxSeconds = 30;

        public const long MaxBytes = 16L * 1024L * 1024L;

        public static int MaxMegabytes => (int)(MaxBytes / (1024L * 1024L));

        /// <summary>Size wins over length: a heavy clip stays too heavy after a trim.</summary>
        public static StatusVideoCheck Check(long sizeBytes, int seconds)
        {
            if (sizeBytes > MaxBytes)
            {
                return StatusVideoCheck.TooLarge;
            }

            return seconds > MaxSeconds ? StatusVideoCheck.TooLong : StatusVideoCheck.Ok;
        }
    }
}
