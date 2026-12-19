// =============================================================================
// CallVideoStates
//
// Mid-call <video state=N> values (meowcaller signaling/video.go).
// =============================================================================
namespace Unison.Core.Helpers.Calls
{
    public static class CallVideoStates
    {
        public const int Disabled = 0;
        public const int Enabled = 1;
        public const int UpgradeRequest = 3;
        public const int UpgradeAccept = 4;
        public const int UpgradeReject = 5;
        public const int Stopped = 6;
        public const int UpgradeCancel = 8;
        public const int UpgradeRequestV2 = 11;

        public const string DecH264 = "H264";
        public const string DecRequest = "H264";
        public const string DecAccept = "H264,AV1";

        public static bool IsUpgradeRequest(int state) =>
            state == UpgradeRequest || state == UpgradeRequestV2;

        public static bool IsPeerCameraOn(int state) =>
            state == Enabled || state == UpgradeRequestV2;
    }
}
