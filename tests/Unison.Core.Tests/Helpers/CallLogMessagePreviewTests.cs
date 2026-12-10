using Proto;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class CallLogMessagePreviewTests
    {
        [Fact]
        public void Connected_with_duration_shows_length_not_enum_name()
        {
            var log = new Message.Types.CallLogMessage
            {
                CallOutcome = Message.Types.CallLogMessage.Types.CallOutcome.Connected,
                DurationSecs = 44
            };

            string preview = CallLogMessagePreview.Format(log);

            Assert.DoesNotContain("Connected", preview);
            Assert.Contains("44", preview);
            Assert.Contains("Voice call", preview);
        }

        [Fact]
        public void Missed_video_is_readable()
        {
            var log = new Message.Types.CallLogMessage
            {
                IsVideo = true,
                CallOutcome = Message.Types.CallLogMessage.Types.CallOutcome.Missed
            };

            Assert.Equal("Missed video call", CallLogMessagePreview.Format(log));
        }

        [Fact]
        public void Accepted_elsewhere_is_readable()
        {
            var log = new Message.Types.CallLogMessage
            {
                CallOutcome = Message.Types.CallLogMessage.Types.CallOutcome.AcceptedElsewhere
            };

            Assert.Equal("Answered on another device", CallLogMessagePreview.Format(log));
        }
    }
}
