using Unison.Core.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class ContactVcardWriterTests
    {
        [Fact]
        public void Builds_whatsapp_style_vcard_with_waid()
        {
            ContactCardShare card = ContactVcardWriter.Build("Bob", "+55 11 88877-7666", "5511888777666");

            Assert.Equal("Bob", card.DisplayName);
            Assert.Contains("FN:Bob", card.Vcard);
            Assert.Contains("waid=5511888777666", card.Vcard);
            Assert.Contains("TEL;type=CELL;waid=5511888777666:5511888777666", card.Vcard);
            Assert.StartsWith("BEGIN:VCARD", card.Vcard);
            Assert.EndsWith("END:VCARD", card.Vcard);
        }

        [Fact]
        public void Round_trips_through_reader()
        {
            ContactCardShare card = ContactVcardWriter.Build("Alice", "5511999888777");
            ContactVcardInfo info = ContactVcardReader.Read(null, card.Vcard);

            Assert.Equal("Alice", info.DisplayName);
            Assert.Equal("5511999888777", info.Waid);
            Assert.Equal("5511999888777@s.whatsapp.net", info.Jid);
        }
    }
}
