// =============================================================================
// CallLogMessagePreview
//
// Humanize Message.CallLogMessage.CallOutcome for chat list / bubble text.
// Proto ToString() ("Connected", "AcceptedElsewhere") is not product copy.
// =============================================================================
using Proto;
using Unison.Core.Helpers.Calls;

namespace Unison.WhatsAppClient.Helpers
{
    public static class CallLogMessagePreview
    {
        public static string Format(Message.Types.CallLogMessage callLog)
        {
            if (callLog == null)
            {
                return "[Call]";
            }

            bool isVideo = callLog.IsVideo;
            int duration = callLog.HasDurationSecs
                ? CallWireMetrics.NormalizeDurationSeconds(callLog.DurationSecs)
                : 0;
            switch (callLog.CallOutcome)
            {
                case Message.Types.CallLogMessage.Types.CallOutcome.Missed:
                    return isVideo ? "Missed video call" : "Missed voice call";
                case Message.Types.CallLogMessage.Types.CallOutcome.Rejected:
                    return isVideo ? "Rejected video call" : "Rejected voice call";
                case Message.Types.CallLogMessage.Types.CallOutcome.Failed:
                    return isVideo ? "Failed video call" : "Failed voice call";
                case Message.Types.CallLogMessage.Types.CallOutcome.AcceptedElsewhere:
                    return "Answered on another device";
                case Message.Types.CallLogMessage.Types.CallOutcome.Ongoing:
                    return isVideo ? "Ongoing video call" : "Ongoing voice call";
                case Message.Types.CallLogMessage.Types.CallOutcome.SilencedByDnd:
                    return "Silenced call";
                case Message.Types.CallLogMessage.Types.CallOutcome.SilencedUnknownCaller:
                    return "Silenced unknown caller";
                case Message.Types.CallLogMessage.Types.CallOutcome.Connected:
                default:
                    if (duration > 0)
                    {
                        string length = CallDurationFormatter.Format(duration, strings: null);
                        return (isVideo ? "Video call" : "Voice call") +
                               (string.IsNullOrWhiteSpace(length) ? string.Empty : " · " + length);
                    }

                    return isVideo ? "Video call" : "Voice call";
            }
        }
    }
}
