using Unison.Core.Models;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Core.Tests.Helpers;

/// <summary>
/// Reading an incoming envelope for what to put on screen. This is a cascade of "if this field is
/// set, it is that kind of message", and the order of the arms is load-bearing.
/// </summary>
public class MessageRenderReaderTests
{
    [Fact]
    public void Nothing_in_means_nothing_out()
    {
        Assert.Null(MessageRenderReader.Read(null));
    }

    [Fact]
    public void An_envelope_with_no_recognised_content_is_not_rendered()
    {
        Assert.Null(MessageRenderReader.Read(new Proto.Message()));
    }

    [Fact]
    public void Plain_text_is_read_straight_off_the_conversation_field()
    {
        var msg = new Proto.Message { Conversation = "hello" };

        Assert.Equal("hello", MessageRenderReader.Read(msg).Content);
    }

    [Fact]
    public void Formatted_text_comes_from_the_extended_field()
    {
        var msg = new Proto.Message
        {
            ExtendedTextMessage = new Proto.Message.Types.ExtendedTextMessage { Text = "hi there" }
        };

        Assert.Equal("hi there", MessageRenderReader.Read(msg).Content);
    }

    [Fact]
    public void A_poll_from_a_current_WhatsApp_is_read()
    {
        // V3 is what a poll sent today actually arrives as. Reading only V1 meant these fell off
        // the end of the cascade as unknown and were never drawn, while the background task - which
        // reads all three versions - still raised a toast for them.
        var msg = new Proto.Message
        {
            PollCreationMessageV3 = new Proto.Message.Types.PollCreationMessage { Name = "lunch?" }
        };

        Assert.Equal("[Poll] lunch?", MessageRenderReader.Read(msg).Content);
    }

    [Fact]
    public void The_middle_poll_version_is_read_too()
    {
        var msg = new Proto.Message
        {
            PollCreationMessageV2 = new Proto.Message.Types.PollCreationMessage { Name = "dinner?" }
        };

        Assert.Equal("[Poll] dinner?", MessageRenderReader.Read(msg).Content);
    }

    [Fact]
    public void The_oldest_poll_version_is_still_read()
    {
        var msg = new Proto.Message
        {
            PollCreationMessage = new Proto.Message.Types.PollCreationMessage { Name = "coffee?" }
        };

        Assert.Equal("[Poll] coffee?", MessageRenderReader.Read(msg).Content);
    }

    [Fact]
    public void A_poll_carrying_more_than_one_version_is_read_as_the_newest()
    {
        var msg = new Proto.Message
        {
            PollCreationMessage = new Proto.Message.Types.PollCreationMessage { Name = "old" },
            PollCreationMessageV3 = new Proto.Message.Types.PollCreationMessage { Name = "new" }
        };

        Assert.Equal("[Poll] new", MessageRenderReader.Read(msg).Content);
    }

    [Fact]
    public void A_live_location_is_read_like_a_location()
    {
        var msg = new Proto.Message
        {
            LiveLocationMessage = new Proto.Message.Types.LiveLocationMessage()
        };

        Assert.Equal("[Location]", MessageRenderReader.Read(msg).Content);
    }

    [Fact]
    public void A_handful_of_contact_cards_is_read_as_contacts()
    {
        var msg = new Proto.Message
        {
            ContactsArrayMessage = new Proto.Message.Types.ContactsArrayMessage()
        };

        Assert.Equal("[Contacts]", MessageRenderReader.Read(msg).Content);
    }

    [Fact]
    public void A_sticker_that_also_carries_an_image_is_read_as_a_sticker()
    {
        // The reason the sticker arm sits above the image arm. A live envelope merged field by
        // field can end up with both set, and the ImageMessage in that case is the sticker's
        // thumbnail - so checking image first renders a stray picture instead of the sticker.
        var msg = new Proto.Message
        {
            StickerMessage = new Proto.Message.Types.StickerMessage(),
            ImageMessage = new Proto.Message.Types.ImageMessage()
        };

        MessageRenderInfo info = MessageRenderReader.Read(msg);

        Assert.True(info.IsSticker);
        Assert.False(info.IsImage);
        Assert.Equal(ChatPreviewKind.Sticker, info.PreviewKind);
    }

    [Fact]
    public void An_image_keeps_its_caption_and_says_it_is_an_image()
    {
        var msg = new Proto.Message
        {
            ImageMessage = new Proto.Message.Types.ImageMessage { Caption = "at the beach" }
        };

        MessageRenderInfo info = MessageRenderReader.Read(msg);

        Assert.True(info.IsImage);
        Assert.Equal("at the beach", info.Caption);
        Assert.NotNull(info.ImageMessage);
        Assert.Equal(ChatPreviewKind.Image, info.PreviewKind);
    }

    [Fact]
    public void An_image_with_no_caption_still_has_a_caption_string_rather_than_null()
    {
        // Callers concatenate this into the list preview; null here surfaced as a crash once.
        MessageRenderInfo info = MessageRenderReader.Read(new Proto.Message
        {
            ImageMessage = new Proto.Message.Types.ImageMessage()
        });

        Assert.Equal(string.Empty, info.Caption);
    }

    [Fact]
    public void A_video_is_read_as_a_video()
    {
        MessageRenderInfo info = MessageRenderReader.Read(new Proto.Message
        {
            VideoMessage = new Proto.Message.Types.VideoMessage { Caption = "the goal" }
        });

        Assert.True(info.IsVideo);
        Assert.Equal("the goal", info.Caption);
        Assert.Equal(ChatPreviewKind.Video, info.PreviewKind);
    }

    [Fact]
    public void A_ptv_video_note_is_read_as_a_video_like_baileys()
    {
        // Baileys maps ptvMessage onto the same VideoMessage shape (status / circle clips).
        MessageRenderInfo info = MessageRenderReader.Read(new Proto.Message
        {
            PtvMessage = new Proto.Message.Types.VideoMessage { Caption = "note", Seconds = 7 }
        });

        Assert.True(info.IsVideo);
        Assert.Equal("note", info.Caption);
        Assert.NotNull(info.VideoMessage);
        Assert.Equal(7u, info.VideoMessage.Seconds);
        Assert.Equal(ChatPreviewKind.Video, info.PreviewKind);
    }

    [Fact]
    public void A_document_is_read_as_a_document()
    {
        MessageRenderInfo info = MessageRenderReader.Read(new Proto.Message
        {
            DocumentMessage = new Proto.Message.Types.DocumentMessage { FileName = "invoice.pdf" }
        });

        Assert.True(info.IsDocument);
        Assert.Contains("invoice.pdf", info.Content);
        Assert.Equal(ChatPreviewKind.Document, info.PreviewKind);
    }

    [Fact]
    public void A_voice_note_is_distinguished_from_an_audio_file()
    {
        // Both are AudioMessage; only the push-to-talk flag separates a recorded note from a
        // music file, and they do not read the same in the list.
        MessageRenderInfo voice = MessageRenderReader.Read(new Proto.Message
        {
            AudioMessage = new Proto.Message.Types.AudioMessage { Ptt = true }
        });
        MessageRenderInfo audio = MessageRenderReader.Read(new Proto.Message
        {
            AudioMessage = new Proto.Message.Types.AudioMessage { Ptt = false }
        });

        Assert.True(voice.IsVoice);
        Assert.False(audio.IsVoice);
        Assert.True(voice.IsAudio);
        Assert.True(audio.IsAudio);
        Assert.NotEqual(voice.Content, audio.Content);
    }

    [Fact]
    public void Both_kinds_of_audio_preview_as_voice()
    {
        // The list has one bucket for sound.
        MessageRenderInfo audio = MessageRenderReader.Read(new Proto.Message
        {
            AudioMessage = new Proto.Message.Types.AudioMessage { Ptt = false }
        });

        Assert.Equal(ChatPreviewKind.Voice, audio.PreviewKind);
    }

    [Fact]
    public void A_reaction_is_not_a_row_in_the_timeline()
    {
        // It changes a message that is already there, so it must not render as its own bubble.
        var msg = new Proto.Message
        {
            ReactionMessage = new Proto.Message.Types.ReactionMessage { Text = "👍" }
        };

        Assert.Null(MessageRenderReader.Read(msg));
    }

    [Fact]
    public void An_encrypted_reaction_is_not_a_row_in_the_timeline()
    {
        var msg = new Proto.Message
        {
            EncReactionMessage = new Proto.Message.Types.EncReactionMessage
            {
                TargetMessageKey = new Proto.MessageKey { Id = "parent-1" }
            }
        };

        Assert.Null(MessageRenderReader.Read(msg));
    }

    [Fact]
    public void A_revocation_is_not_a_row_either()
    {
        // Type 0 is the delete, applied as an update to the original message.
        var msg = new Proto.Message
        {
            ProtocolMessage = new Proto.Message.Types.ProtocolMessage
            {
                Type = Proto.Message.Types.ProtocolMessage.Types.Type.Revoke
            }
        };

        Assert.Null(MessageRenderReader.Read(msg));
    }

    [Fact]
    public void A_poll_is_announced_by_its_question()
    {
        MessageRenderInfo info = MessageRenderReader.Read(new Proto.Message
        {
            PollCreationMessage = new Proto.Message.Types.PollCreationMessage { Name = "Lunch?" }
        });

        Assert.Contains("Lunch?", info.Content);
        Assert.Equal(ChatPreviewKind.Text, info.PreviewKind);
    }

    [Fact]
    public void A_shared_contact_is_announced_by_name()
    {
        MessageRenderInfo info = MessageRenderReader.Read(new Proto.Message
        {
            ContactMessage = new Proto.Message.Types.ContactMessage
            {
                DisplayName = "Alice",
                Vcard = "BEGIN:VCARD\nVERSION:3.0\nFN:Alice\nTEL;waid=5511999999999:+55 11 99999-9999\nEND:VCARD"
            }
        });

        Assert.Contains("Alice", info.Content);
        Assert.True(info.IsContact);
        Assert.Equal(ChatPreviewKind.Contact, info.PreviewKind);
        Assert.Equal("Alice", info.ContactDisplayName);
        Assert.Equal("5511999999999@s.whatsapp.net", info.ContactJid);
    }

    [Fact]
    public void A_location_renders_without_needing_any_detail()
    {
        MessageRenderInfo info = MessageRenderReader.Read(new Proto.Message
        {
            LocationMessage = new Proto.Message.Types.LocationMessage()
        });

        Assert.False(string.IsNullOrWhiteSpace(info.Content));
    }

    [Fact]
    public void An_interactive_business_message_reads_the_body_text()
    {
        var msg = new Proto.Message
        {
            InteractiveMessage = new Proto.Message.Types.InteractiveMessage
            {
                Body = new Proto.Message.Types.InteractiveMessage.Types.Body
                {
                    Text = "Your order is ready"
                }
            }
        };

        Assert.Equal("Your order is ready", MessageRenderReader.Read(msg).Content);
    }

    [Fact]
    public void A_hydrated_template_reads_the_content_text()
    {
        var msg = new Proto.Message
        {
            TemplateMessage = new Proto.Message.Types.TemplateMessage
            {
                HydratedFourRowTemplate =
                    new Proto.Message.Types.TemplateMessage.Types.HydratedFourRowTemplate
                    {
                        HydratedContentText = "Promo ends tonight"
                    }
            }
        };

        Assert.Equal("Promo ends tonight", MessageRenderReader.Read(msg).Content);
    }

    [Fact]
    public void A_buttons_message_without_text_still_shows_a_placeholder()
    {
        var msg = new Proto.Message
        {
            ButtonsMessage = new Proto.Message.Types.ButtonsMessage()
        };

        Assert.Equal("[Message]", MessageRenderReader.Read(msg).Content);
    }
}
