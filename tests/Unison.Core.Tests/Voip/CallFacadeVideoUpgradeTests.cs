using System.Threading.Tasks;
using Unison.Core.Helpers.Calls;
using Unison.Core.Models;
using Unison.Voip.Null;
using Unison.WhatsAppClient.Calls;
using Xunit;

namespace Unison.Core.Tests.Voip
{
    public sealed class CallFacadeVideoUpgradeTests
    {
        [Fact]
        public async Task RequestVideoUpgrade_sends_state_11_and_marks_pending()
        {
            var signaling = new NullCallSignalingChannel();
            var facade = new CallFacade(signaling, jid => false);
            facade.NotifyCallEvents(new[]
            {
                new CallEventNotifyRequest
                {
                    CallId = "c1",
                    ChatJid = "peer@s.whatsapp.net",
                    CallerJid = "peer@s.whatsapp.net",
                    Kind = CallEventChromeKind.Incoming,
                    TimestampUtc = System.DateTime.UtcNow,
                    ActionTag = "offer"
                }
            });
            await facade.AnswerActiveCallAsync();

            await facade.RequestVideoUpgradeAsync();

            Assert.Equal(1, signaling.VideoStateCount);
            Assert.Equal(CallVideoStates.UpgradeRequestV2, signaling.LastVideoState);
            Assert.Equal(CallVideoStates.DecRequest, signaling.LastVideoDec);
            Assert.True(facade.ActiveCall.IsUpgradePending);
            Assert.True(facade.ActiveCall.IsSendingVideo);
            Assert.True(facade.ActiveCall.IsVideo);
        }

        [Fact]
        public async Task Peer_upgrade_request_sets_IsUpgradeRequested()
        {
            var facade = new CallFacade(NullCallSignalingChannel.Instance, jid => false);
            facade.NotifyCallEvents(new[]
            {
                new CallEventNotifyRequest
                {
                    CallId = "c1",
                    ChatJid = "peer@s.whatsapp.net",
                    CallerJid = "peer@s.whatsapp.net",
                    Kind = CallEventChromeKind.Incoming,
                    TimestampUtc = System.DateTime.UtcNow,
                    ActionTag = "offer"
                }
            });
            await facade.AnswerActiveCallAsync();

            facade.NotifyCallEvents(new[]
            {
                new CallEventNotifyRequest
                {
                    CallId = "c1",
                    ChatJid = "peer@s.whatsapp.net",
                    CallerJid = "peer@s.whatsapp.net",
                    Kind = CallEventChromeKind.Incoming,
                    TimestampUtc = System.DateTime.UtcNow,
                    ActionTag = "video",
                    IsSignalingControl = true,
                    VideoState = CallVideoStates.UpgradeRequestV2,
                    VideoOrientation = 1
                }
            });

            Assert.True(facade.ActiveCall.IsUpgradeRequested);
            Assert.True(facade.ActiveCall.IsVideo);
            Assert.Equal(1, facade.ActiveCall.PeerVideoOrientation);
        }
    }
}
