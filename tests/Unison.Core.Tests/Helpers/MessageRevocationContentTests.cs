using Unison.Core.Helpers;
using Unison.Core.Models;
using Xunit;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Core.Tests.Helpers
{
    public class MessageRevocationContentTests
    {
        [Fact]
        public void Tombstone_flags_the_message_and_clears_media_but_keeps_the_original_text()
        {
            var message = new ChatMessage
            {
                Content = "photo",
                Caption = "cap",
                Kind = ChatMessageKind.Image,
                IsImage = true,
                ImageUri = "file://x",
                ImageUrl = "https://x",
                IsAudio = true,
                AudioUri = "file://a"
            };

            MessageRevocationContent.ApplyTombstone(message);

            Assert.True(message.IsRevoked);
            Assert.Equal("photo", message.Content);
            Assert.Equal("cap", message.Caption);
            Assert.Equal(ChatMessageKind.Text, message.Kind);
            Assert.False(message.IsImage);
            Assert.Null(message.ImageUri);
            Assert.Null(message.ImageUrl);
            Assert.False(message.IsAudio);
            Assert.Null(message.AudioUri);
        }

        [Fact]
        public void Tombstoned_document_no_longer_renders_as_a_document_but_keeps_the_original_text()
        {
            var message = new ChatMessage
            {
                Content = "[Document] Internet outages.txt",
                Kind = ChatMessageKind.Document,
                DocumentFileName = "Internet outages.txt",
                DocumentFileLengthBytes = 529,
                DocumentUri = "ms-appdata:///local/doc.txt",
                DocumentMediaKeyBase64 = "a2V5"
            };

            MessageRevocationContent.ApplyTombstone(message);

            Assert.False(message.IsDocument);
            Assert.False(message.HasDocumentFileSize);
            Assert.Null(message.DocumentUri);
            Assert.Null(message.DocumentMediaKeyBase64);
            Assert.Equal("[Document] Internet outages.txt", message.Content);
        }

        [Fact]
        public void A_reloaded_revoked_row_with_a_document_tag_is_not_a_document()
        {
            var message = new ChatMessage
            {
                Content = "[Document] Internet outages.txt",
                DocumentFileLengthBytes = 529,
                IsRevoked = true
            };

            Assert.False(message.IsDocument);
            Assert.False(message.NeedsDocumentDownload);
        }
    }
}
