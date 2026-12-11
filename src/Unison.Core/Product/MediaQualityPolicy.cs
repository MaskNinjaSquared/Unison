// =============================================================================
// MediaQualityPolicy
//
// Unison product decision for media quality: desktop shows the HD copy of a
// dual-upload photo / video; phones keep the standard copy (bandwidth, memory
// and decoder limits on Windows 10 Mobile), matching the official phone app.
// =============================================================================
using Unison.Core.Contracts.Tuning;

namespace Unison.Core.Product
{
    public sealed class MediaQualityPolicy : IMediaQualityTuning
    {
        public MediaQualityPolicy(bool isMobile)
        {
            PreferHdDualUpload = !isMobile;
        }

        public bool PreferHdDualUpload { get; }
    }
}
