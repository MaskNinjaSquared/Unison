using System.Text;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class WebPSignatureTests
    {
        [Theory]
        [InlineData("image/webp", true)]
        [InlineData("IMAGE/WEBP", true)]
        [InlineData("image/jpeg", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Mime_names_webp(string mime, bool expected)
        {
            Assert.Equal(expected, WebPSignature.IsWebPMime(mime));
        }

        [Fact]
        public void Riff_webp_container_is_recognised()
        {
            byte[] bytes = Encoding.ASCII.GetBytes("RIFF\0\0\0\0WEBPVP8 ");

            Assert.True(WebPSignature.IsWebPPayload(bytes));
        }

        [Fact]
        public void Riff_wave_container_is_not_webp()
        {
            byte[] bytes = Encoding.ASCII.GetBytes("RIFF\0\0\0\0WAVEfmt ");

            Assert.False(WebPSignature.IsWebPPayload(bytes));
        }

        [Fact]
        public void Short_or_missing_payload_is_not_webp()
        {
            Assert.False(WebPSignature.IsWebPPayload(null));
            Assert.False(WebPSignature.IsWebPPayload(Encoding.ASCII.GetBytes("RIFF\0\0\0\0WEB")));
        }
    }
}
