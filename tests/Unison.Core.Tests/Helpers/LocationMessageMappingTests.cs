using System;
using Proto;
using Unison.Core.Helpers;
using Unison.Core.Mappers;
using Unison.Core.Models;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Core.Tests.Helpers;

/// <summary>
/// A shared location used to be read as plain text "[Location]" on every path except the local
/// send: the bubble, the chat-list strip and the history row all lost the kind. These pin the
/// kind end to end — envelope, live snapshot, history sync, SQLite round trip and quote stub.
/// </summary>
public class LocationMessageMappingTests
{
    private static WebMessageInfo Envelope(Message message)
    {
        return new WebMessageInfo
        {
            Key = new MessageKey { Id = "3EB0LOC", FromMe = false },
            Message = message,
            MessageTimestamp = 1_700_000_000
        };
    }

    // --- Envelope ---------------------------------------------------------------

    [Fact]
    public void A_named_location_is_a_location_announced_by_its_name()
    {
        MessageRenderInfo info = MessageRenderReader.Read(new Message
        {
            LocationMessage = new Message.Types.LocationMessage
            {
                DegreesLatitude = 48.8584,
                DegreesLongitude = 2.2945,
                Name = "Eiffel Tower",
                Address = "Champ de Mars, Paris"
            }
        });

        Assert.True(info.IsLocation);
        Assert.Equal(ChatPreviewKind.Location, info.PreviewKind);
        Assert.Equal("Eiffel Tower", info.Content);
    }

    [Fact]
    public void A_location_with_only_an_address_is_announced_by_the_address()
    {
        MessageRenderInfo info = MessageRenderReader.Read(new Message
        {
            LocationMessage = new Message.Types.LocationMessage { Address = "Rua Augusta, 100" }
        });

        Assert.Equal(ChatPreviewKind.Location, info.PreviewKind);
        Assert.Equal("Rua Augusta, 100", info.Content);
    }

    [Fact]
    public void A_bare_pin_falls_back_to_the_location_marker()
    {
        MessageRenderInfo info = MessageRenderReader.Read(new Message
        {
            LocationMessage = new Message.Types.LocationMessage()
        });

        Assert.Equal(ChatPreviewKind.Location, info.PreviewKind);
        Assert.Equal(MediaPreviewTag.Location, info.Content);
    }

    [Fact]
    public void A_live_location_is_a_location_too()
    {
        MessageRenderInfo info = MessageRenderReader.Read(new Message
        {
            LiveLocationMessage = new Message.Types.LiveLocationMessage { Caption = "on my way" }
        });

        Assert.True(info.IsLocation);
        Assert.Equal(ChatPreviewKind.Location, info.PreviewKind);
        Assert.Equal("on my way", info.Content);
    }

    [Fact]
    public void A_live_location_without_a_caption_gets_the_marker()
    {
        MessageRenderInfo info = MessageRenderReader.Read(new Message
        {
            LiveLocationMessage = new Message.Types.LiveLocationMessage()
        });

        Assert.Equal(ChatPreviewKind.Location, info.PreviewKind);
        Assert.Equal(MediaPreviewTag.Location, info.Content);
    }

    // --- Live snapshot ----------------------------------------------------------

    [Fact]
    public void The_live_snapshot_carries_the_location_kind()
    {
        var render = new MessageRenderInfo { IsLocation = true, Content = "Eiffel Tower" };

        ChatMessageContentSnapshot snapshot = IncomingChatMessageSnapshot.FromRender(
            render,
            text: "Eiffel Tower",
            isForwarded: false,
            quotedText: null,
            quotedKind: ChatPreviewKind.Text,
            quotedSenderName: null,
            quotedParticipantJid: null,
            quotedMessageId: null,
            mentionedJids: null);

        Assert.Equal(ChatMessageKind.Location, snapshot.Kind);
    }

    // --- Kind round trip and preview strip ----------------------------------------

    [Fact]
    public void The_kind_survives_the_round_trip_between_the_two_enums()
    {
        Assert.Equal(ChatPreviewKind.Location, ChatPreviewNormalizer.ToPreviewKind(ChatMessageKind.Location));
        Assert.Equal(ChatMessageKind.Location, ChatPreviewNormalizer.FromPreviewKind(ChatPreviewKind.Location));
        Assert.Equal(
            ChatMessageKind.Location,
            ChatPreviewNormalizer.FromPreviewKind(ChatPreviewNormalizer.ToPreviewKind(ChatMessageKind.Location)));
    }

    [Fact]
    public void The_list_strip_drops_the_marker_so_only_the_chip_shows()
    {
        ChatPreviewNormalizer.Normalize(
            MediaPreviewTag.Location,
            ChatPreviewKind.Location,
            out ChatPreviewKind kind,
            out string text);

        Assert.Equal(ChatPreviewKind.Location, kind);
        Assert.Equal(string.Empty, text);
    }

    [Fact]
    public void The_list_strip_keeps_the_place_name()
    {
        ChatPreviewNormalizer.Normalize(
            "Eiffel Tower",
            ChatPreviewKind.Location,
            out _,
            out string text);

        Assert.Equal("Eiffel Tower", text);
    }

    [Fact]
    public void A_location_message_infers_the_location_preview_kind()
    {
        var message = new ChatMessage { Kind = ChatMessageKind.Location, Content = "Eiffel Tower" };

        Assert.Equal(ChatPreviewKind.Location, ChatPreviewNormalizer.InferKindFromMessage(message));
    }

    [Fact]
    public void The_marker_has_the_spelling_the_notification_layer_matches()
    {
        // Unison.Background keeps its own copy of this string to pick the toast label.
        Assert.Equal("[Location]", MediaPreviewTag.Location);
        Assert.Equal(MediaPreviewTag.Location, MediaPreviewTag.ForKind(ChatPreviewKind.Location));
    }

    [Theory]
    [InlineData("Eiffel Tower", "Champ de Mars", "Eiffel Tower")]
    [InlineData("", "Champ de Mars", "Champ de Mars")]
    [InlineData("  ", null, "[Location]")]
    [InlineData(null, null, "[Location]")]
    public void The_label_is_the_name_then_the_address_then_the_marker(string? name, string? address, string expected)
    {
        Assert.Equal(expected, MediaPreviewTag.ForLocation(name, address));
    }

    // --- History sync -----------------------------------------------------------

    [Fact]
    public void A_bare_pin_from_history_sync_is_listed_as_a_location()
    {
        var msg = new Message { LocationMessage = new Message.Types.LocationMessage() };

        Assert.True(HistorySyncContentFilter.TryGetListableContent(
            Envelope(msg),
            out _,
            out ChatPreviewKind kind,
            out _));
        Assert.Equal(ChatPreviewKind.Location, kind);
    }

    [Fact]
    public void A_location_with_nothing_written_on_it_is_still_renderable()
    {
        // The marker is stripped from the body, so an empty body must not drop the row.
        Assert.True(HistorySyncContentFilter.HasRenderableContent(string.Empty, ChatPreviewKind.Location));
    }

    [Fact]
    public void A_history_chunk_writes_a_location_row()
    {
        var sync = new HistorySync();
        var conv = new Conversation { Id = "5511999999999@s.whatsapp.net" };
        conv.Messages.Add(new HistorySyncMsg
        {
            Message = Envelope(new Message
            {
                LocationMessage = new Message.Types.LocationMessage { Name = "Eiffel Tower" }
            })
        });
        sync.Conversations.Add(conv);

        HistoryMessageWriteBatch batch = HistoryMessageBuilder.Build(sync, "sync-1");

        HistoryMessage row = Assert.Single(batch.Messages);
        Assert.Equal(ChatPreviewKind.Location, row.Kind);
        Assert.Equal("Eiffel Tower", row.Body);
    }

    // --- SQLite round trip ------------------------------------------------------

    [Fact]
    public void A_stored_bare_pin_reads_back_as_a_location_with_the_marker()
    {
        var row = new HistoryMessage
        {
            ChatJid = "5511999999999@s.whatsapp.net",
            MessageId = "3EB0LOC",
            Kind = ChatPreviewKind.Location,
            Body = string.Empty,
            TimestampUtc = new DateTime(2024, 1, 2, 15, 30, 0, DateTimeKind.Utc)
        };

        ChatMessage message = HistoryMessageMapper.ToChatMessage(row);

        Assert.Equal(ChatMessageKind.Location, message.Kind);
        Assert.Equal(MediaPreviewTag.Location, message.Content);
    }

    [Fact]
    public void A_live_location_bubble_survives_persistence()
    {
        var live = new ChatMessage
        {
            Id = "3EB0LOC",
            RemoteJid = "5511999999999@s.whatsapp.net",
            Kind = ChatMessageKind.Location,
            Content = "Eiffel Tower",
            Timestamp = new DateTime(2024, 1, 2, 15, 30, 0, DateTimeKind.Utc)
        };

        HistoryMessage row = HistoryLiveMessageMapper.ToHistoryMessage(live.RemoteJid, live);
        ChatMessage back = HistoryMessageMapper.ToChatMessage(row);

        Assert.Equal(ChatPreviewKind.Location, row.Kind);
        Assert.Equal(ChatMessageKind.Location, back.Kind);
        Assert.Equal("Eiffel Tower", back.Content);
    }

    [Fact]
    public void Coordinates_survive_the_history_round_trip()
    {
        var live = new ChatMessage
        {
            Id = "3EB0LOC",
            RemoteJid = "5511999999999@s.whatsapp.net",
            Kind = ChatMessageKind.Location,
            Content = "Eiffel Tower",
            LocationLatitude = 48.8584,
            LocationLongitude = 2.2945,
            HasLocationCoordinates = true,
            LocationAddress = "Champ de Mars, Paris",
            Timestamp = new DateTime(2024, 1, 2, 15, 30, 0, DateTimeKind.Utc)
        };

        HistoryMessage row = HistoryLiveMessageMapper.ToHistoryMessage(live.RemoteJid, live);
        ChatMessage back = HistoryMessageMapper.ToChatMessage(row);

        Assert.True(LocationGeoCodec.TryParse(row.MediaUrl, out _, out _));
        Assert.Equal("Champ de Mars, Paris", row.MediaDirectPath);
        Assert.True(back.HasLocationCoordinates);
        Assert.Equal(48.8584, back.LocationLatitude, 5);
        Assert.Equal(2.2945, back.LocationLongitude, 5);
        Assert.Equal("Champ de Mars, Paris", back.LocationAddress);
    }

    // --- Chat-list fallback bubble ----------------------------------------------

    [Fact]
    public void A_preview_fallback_for_a_bare_pin_shows_the_marker()
    {
        var chat = new ChatItem
        {
            JID = "5511999999999@s.whatsapp.net",
            LastMessage = string.Empty,
            LastMessageKind = ChatPreviewKind.Location
        };

        ChatMessage fallback = ChatPreviewMessageFactory.TryCreate(chat);

        Assert.NotNull(fallback);
        Assert.Equal(MediaPreviewTag.Location, fallback.Content);
    }

    // --- Quote stub -------------------------------------------------------------

    [Fact]
    public void Quoting_a_location_tells_the_other_phone_it_was_a_location()
    {
        Message stub = QuotedMessageStub.Create(new OutgoingQuote
        {
            Kind = ChatPreviewKind.Location,
            Text = "Eiffel Tower"
        });

        Assert.NotNull(stub.LocationMessage);
        Assert.Equal("Eiffel Tower", stub.LocationMessage.Name);
    }

    [Fact]
    public void Quoting_a_bare_pin_does_not_send_the_marker_as_a_place_name()
    {
        Message stub = QuotedMessageStub.Create(new OutgoingQuote
        {
            Kind = ChatPreviewKind.Location,
            Text = MediaPreviewTag.Location
        });

        Assert.NotNull(stub.LocationMessage);
        Assert.Equal(string.Empty, stub.LocationMessage.Name);
    }

    // --- Export -----------------------------------------------------------------

    [Fact]
    public void Export_labels_a_location_like_the_whatsapp_export()
    {
        var named = new HistoryMessage { Kind = ChatPreviewKind.Location, Body = "Eiffel Tower" };
        var bare = new HistoryMessage { Kind = ChatPreviewKind.Location, Body = string.Empty };

        Assert.Equal("localização: Eiffel Tower", WhatsAppChatExportFormatter.FormatBody(named, false, out _));
        Assert.Equal("localização", WhatsAppChatExportFormatter.FormatBody(bare, false, out _));
    }
}
