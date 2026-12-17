// =============================================================================
// IMediaQualityTuning
//
// Media quality knobs the WhatsApp client executes with. The product layer
// decides the value (device family); the client never sees that concept.
// =============================================================================
namespace Unison.Core.Contracts.Tuning
{
    public interface IMediaQualityTuning
    {
        /// <summary>
        /// When the sender uploads a photo / video twice (standard + HD), show the HD copy in
        /// the single bubble instead of the standard one. HEVC copies are never preferred.
        /// </summary>
        bool PreferHdDualUpload { get; }
    }
}
