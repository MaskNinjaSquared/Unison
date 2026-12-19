// =============================================================================
// CallVideoStateInfo
//
// Peer mid-call video stanza (meowcaller VideoState), for the call screen.
// =============================================================================
namespace Unison.Core.Models
{
    public sealed class CallVideoStateInfo
    {
        public CallVideoStateInfo(int state, int orientation = 0, string dec = null)
        {
            State = state;
            Orientation = orientation < 0 || orientation > 3 ? 0 : orientation;
            Dec = dec;
        }

        public int State { get; }

        /// <summary>Quarter turns clockwise (0..3) to display the peer upright.</summary>
        public int Orientation { get; }

        public string Dec { get; }

        public bool PeerCameraActive =>
            Helpers.Calls.CallVideoStates.IsPeerCameraOn(State);

        public bool UpgradeRequested =>
            Helpers.Calls.CallVideoStates.IsUpgradeRequest(State);
    }
}
