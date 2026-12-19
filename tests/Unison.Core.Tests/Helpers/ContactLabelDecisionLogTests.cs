using System.Collections.Generic;
using Unison.Core.Helpers;
using Unison.Core.State;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class ContactLabelDecisionLogTests
    {
        private const string Self = "5511999990000@s.whatsapp.net";
        private const string Peer = "5511888880000@s.whatsapp.net";

        private readonly List<string> _lines = new List<string>();

        private ContactLabelDecisionLog Create()
        {
            var table = new JidAliasTable();
            table.BindSelf(() => Self, () => null);
            return new ContactLabelDecisionLog(table, _lines.Add);
        }

        [Fact]
        public void Self_marker_on_self_and_on_a_peer_log_differently()
        {
            ContactLabelDecisionLog log = Create();
            var rejected = new ContactLabelResult { Rejection = ContactLabelRejection.SelfMarker };

            log.Write(rejected, Self);
            log.Write(rejected, Peer);

            Assert.Contains("SELF JID", _lines[0]);
            Assert.Contains("NON-SELF JID", _lines[1]);
        }

        [Fact]
        public void Stripped_marker_is_logged_with_before_and_after()
        {
            Create().Write(
                new ContactLabelResult { Original = "Ana (You)", Label = "Ana", MarkerStripped = true },
                Peer);

            Assert.Contains("'Ana (You)' -> 'Ana'", Assert.Single(_lines));
        }

        [Fact]
        public void Phone_rejections_stay_off_the_verbose_log()
        {
            ContactLabelDecisionLog log = Create();

            log.Write(new ContactLabelResult { Rejection = ContactLabelRejection.PhoneEcho }, Peer);
            log.Write(new ContactLabelResult { Rejection = ContactLabelRejection.MaskedPhone }, Peer);

            Assert.Empty(_lines);
        }
    }
}
