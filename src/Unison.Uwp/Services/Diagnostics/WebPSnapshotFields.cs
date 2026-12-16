using Unison.Core.Models;
using Unison.Uwp.Helpers;

namespace Unison.Uwp.Services.Diagnostics
{
    /// <summary>WinRT codec probes the portable runtime snapshot cannot read itself.</summary>
    internal static class WebPSnapshotFields
    {
        public static void Apply(RuntimeDiagnosticsSnapshot snapshot)
        {
            snapshot.WebPSupportEnabled = WebPHelpers.HasWebPCodec;
            snapshot.WebPApiContract7 = WebPHelpers.HasApiContract7;
            snapshot.WebPDecoderIdListed = WebPHelpers.WebPDecoderIdListed;
            snapshot.WebPDecodeStatus = WebPDecoder.LastDecodeStatus;
            snapshot.WebPLibInPackage = WebPDecoder.LibWebPInPackage;
            snapshot.WebPSharpYuvInPackage = WebPDecoder.LibSharpYuvInPackage;
        }
    }
}
