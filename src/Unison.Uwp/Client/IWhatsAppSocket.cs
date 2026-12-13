// =============================================================================
// IWhatsAppSocket
//
// Everything WhatsAppService needs from a connection, and nothing else.
//
// It is deliberately not a designed interface: it is the exact surface the
// legacy SocketClient already exposes to its one consumer, written down. That is
// what makes it useful - with the dependency stated, a second implementation can
// be built on Unison.Socket and swapped in without WhatsAppService noticing that
// the connection underneath it changed.
//
// The shape here is the legacy shape, warts included: connection state as a
// string, receipts as raw nodes, media as a byte array. Straightening that out is
// the job of the facades, which talk to the new stack directly. This interface
// only has to be faithful enough to let the old class keep working while the new
// one takes over the wire.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Baileys.Client;
using Unison.Baileys.Protocol;
using Unison.Core.Models;

namespace Unison.Uwp.Client
{
    public interface IWhatsAppSocket : IDisposable
    {
        // -- Events ----------------------------------------------------------

        /// <summary>Credentials moved and should be persisted.</summary>
        event EventHandler OnAuthStateUpdate;

        /// <summary>Login completed and the session is usable.</summary>
        event EventHandler OnSessionInitialized;

        event EventHandler<BinaryNode> OnLinkCodeCompanionReg;

        /// <summary>A raw message stanza, before decryption.</summary>
        event EventHandler<BinaryNode> OnMessage;

        event EventHandler<BinaryNode> OnReceiptReceived;

        event EventHandler<Exception> OnError;

        /// <summary>A message we know exists but could not read.</summary>
        event EventHandler<MissingMessageEventArgs> OnMissingMessageDetected;

        event EventHandler<OutgoingMessageStatusEventArgs> OnOutgoingMessageStatusChanged;

        event EventHandler<PresenceUpdateEventArgs> OnPresenceUpdate;

        event EventHandler<global::Proto.HistorySync> OnHistorySyncReceived;

        /// <summary>Connection state as a string, in the legacy vocabulary.</summary>
        event EventHandler<string> OnConnectionUpdate;

        event EventHandler<string> OnQRCodeReceived;

        event EventHandler<string> OnStreamError;

        event Func<object, DecryptedMessageEventArgs, Task> OnDecryptedMessageReceived;

        /// <summary>The server says a collection changed and should be re-synced.</summary>
        event Func<object, DirtyNotificationEventArgs, Task> OnDirtyNotificationReceived;

        /// <summary>The offline backlog has been delivered, with how many stanzas it held.</summary>
        event Func<object, int, Task> OnReceivedPendingNotifications;

        event Func<object, string, Task> OnServerSyncCollectionReceived;

        // -- State -----------------------------------------------------------

        AuthState Auth { get; }

        IKeyStore KeyStore { get; }

        FileKeyStore PersistentKeyStore { get; }

        bool IsConnected { get; }

        bool IsHandshakeComplete { get; }

        /// <summary>True while the first sync after login is still arriving.</summary>
        bool IsAwaitingInitialSync { get; }

        /// <summary>True when the background broker holds the socket instead of us.</summary>
        bool IsSocketOwnedByBroker { get; }

        bool HasFreshConnection(TimeSpan maximumSilence);

        bool HasStalledNodeProcessing(TimeSpan maximumStall);

        // -- Diagnostics -----------------------------------------------------

        int QueuedNodeProcessingCount { get; }

        int PendingQueryCount { get; }

        long DecodedNodeCount { get; }

        long InboundFrameCount { get; }

        DateTime LastInboundFrameUtc { get; }

        DateTime LastNodeProcessingProgressUtc { get; }

        string TransportName { get; }

        // -- Lifecycle -------------------------------------------------------

        Task ConnectAsync();

        void Disconnect();

        /// <summary>
        /// Tells WhatsApp to unlink this device, then closes. <see cref="Disconnect"/> only drops
        /// the connection; this is what makes the phone stop listing us as a linked device.
        /// </summary>
        Task LogoutAsync(string reason = null);

        Task InitializeKeyStoreAsync();

        /// <summary>Round-trips a ping to tell a live socket from one that only looks alive.</summary>
        Task<bool> ProbeConnectionAsync(int timeoutMs = 12000);

        /// <summary>Hands the socket to the background broker so it survives suspension.</summary>
        Task<bool> TransferSocketToBrokerAsync(string reason);

        /// <summary>Takes the socket back from the broker when the app returns to the foreground.</summary>
        Task<bool> ReclaimSocketFromBrokerAsync();

        // -- Operations ------------------------------------------------------

        string GenerateMessageId();

        Task<BinaryNode> QueryGroupMetadataAsync(
            string groupJid,
            System.Threading.CancellationToken cancellationToken = default(System.Threading.CancellationToken));

        Task<BinaryNode> QueryParticipatingGroupsAsync(
            System.Threading.CancellationToken cancellationToken = default(System.Threading.CancellationToken));

        /// <summary>Baileys <c>groupLeave</c> — this account leaves; not a kick.</summary>
        Task LeaveGroupAsync(string groupJid);

        /// <summary>Baileys <c>communityFetchLinkedGroups</c>.</summary>
        Task<System.Collections.Generic.IReadOnlyList<Unison.Core.Models.CommunityLinkedGroupSnapshot>>
            FetchCommunityLinkedGroupsAsync(
                string communityOrGroupJid,
                System.Threading.CancellationToken cancellationToken =
                    default(System.Threading.CancellationToken));

        /// <summary>Join a group by JID and/or invite code.</summary>
        Task<bool> JoinGroupAsync(
            string groupJid,
            string inviteCode = null,
            System.Threading.CancellationToken cancellationToken =
                default(System.Threading.CancellationToken));

        /// <summary>Baileys <c>groupCreate</c>. Returns the new group's JID.</summary>
        Task<string> CreateGroupAsync(
            string subject,
            System.Collections.Generic.IReadOnlyList<string> participantJids);

        /// <summary>Baileys <c>communityCreate</c>. Returns the parent's JID.</summary>
        Task<string> CreateCommunityAsync(string subject, string description);

        /// <summary>Baileys <c>groupToggleEphemeral</c>; 0 turns it off.</summary>
        Task UpdateGroupEphemeralAsync(string groupJid, int seconds);

        /// <summary>Baileys <c>updateProfilePicture</c> with a group as the target. Square JPEG.</summary>
        Task UpdateGroupPictureAsync(string groupJid, byte[] jpeg);

        /// <summary>True = only admins may edit group info (locked).</summary>
        Task UpdateGroupLockedAsync(string groupJid, bool adminsOnly);

        /// <summary>True = only admins may send messages (announcement).</summary>
        Task UpdateGroupAnnouncementAsync(string groupJid, bool adminsOnly);

        /// <summary>True = only admins may add members.</summary>
        Task UpdateGroupMemberAddModeAsync(string groupJid, bool adminsOnly);

        /// <summary>True = join-by-link requires admin approval.</summary>
        Task UpdateGroupJoinApprovalAsync(string groupJid, bool required);

        /// <summary>Baileys <c>updateBlockStatus</c> — block or unblock a direct JID.</summary>
        Task UpdateBlockStatusAsync(string jid, bool block);

        /// <param name="revalidate">
        /// Skip the cached answer, ask the server and keep the fresh one (chat open, broken image).
        /// </param>
        Task<ProfilePictureResult> GetProfilePictureUrlResultAsync(
            string jid,
            string type = "preview",
            bool revalidate = false);

        /// <summary>
        /// Channel (@newsletter) metadata via WMex — name + picture id/path.
        /// Do not use <see cref="GetProfilePictureUrlResultAsync"/> for newsletters.
        /// </summary>
        Task<Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult> GetNewsletterMetadataAsync(
            string jid);

        /// <summary>
        /// Baileys <c>newsletterCreate</c>. Returns the new channel (id + viewer role);
        /// throws when the server refuses it.
        /// </summary>
        Task<Unison.Socket.UseCases.Newsletter.NewsletterMetadataResult> CreateNewsletterAsync(
            string name,
            string description);

        /// <summary>Baileys <c>newsletterUpdatePicture</c>. Square JPEG; throws when refused.</summary>
        Task UpdateNewsletterPictureAsync(string newsletterJid, byte[] jpeg);

        Task<byte[]> DownloadAndDecryptMediaAsync(
            string url,
            string directPath,
            byte[] mediaKey,
            string mediaType,
            byte[] expectedFileEncSha256 = null);

        Task PresenceSubscribeAsync(string toJid);

        /// <summary>
        /// Account-wide online state. The server only forwards contacts' presence to a device
        /// that is available.
        /// </summary>
        Task SendAvailabilityAsync(bool available);

        /// <summary>Pins or unpins a conversation for the whole account.</summary>
        Task SetChatPinnedAsync(string jid, bool pinned);

        /// <summary>Replaces the account Favourites list (complete JID set).</summary>
        Task SetFavoritesListAsync(IEnumerable<string> jids, bool add);

        /// <summary>
        /// Deletes a conversation for the whole account. The range names the tail it covers.
        /// </summary>
        Task DeleteChatAsync(string jid, IEnumerable<Unison.Socket.AppState.RangeMessage> lastMessages);

        /// <summary>
        /// Deletes one message for this account only (app-state deleteMessageForMe).
        /// Timestamp is Unix seconds.
        /// </summary>
        Task DeleteMessageForMeAsync(
            string jid,
            string messageId,
            bool fromMe,
            long messageTimestampUnixSeconds,
            bool deleteMedia = false);

        /// <summary>Clears the conversation's unread state across the account's devices.</summary>
        Task MarkChatReadAsync(string jid, IEnumerable<Unison.Socket.AppState.RangeMessage> lastMessages);

        /// <summary>Tells the senders of those messages that they were read.</summary>
        Task MarkMessagesReadAsync(IEnumerable<Unison.Socket.UseCases.Messages.ReceiptTarget> targets);

        Task<string> SendTextMessageAsync(
            string jid,
            string text,
            string explicitMessageId = null,
            IList<string> mentions = null,
            bool mentionAll = false,
            OutgoingQuote quote = null,
            bool markAsForwarded = false,
            uint forwardingScore = 0);

        /// <summary>
        /// Publishes a text Status to status@broadcast for <paramref name="statusJidList"/>.
        /// Returns the message id.
        /// </summary>
        Task<string> SendTextStatusAsync(
            string text,
            uint backgroundArgb,
            uint textArgb,
            int font,
            IList<string> statusJidList);

        Task<string> SendImageMessageAsync(
            string jid,
            byte[] imageBytes,
            string caption = null,
            string explicitMessageId = null);

        Task<string> SendAudioMessageAsync(
            string jid,
            byte[] audioBytes,
            string mimeType,
            uint durationSeconds,
            bool isVoiceMessage = false,
            string explicitMessageId = null,
            bool viewOnce = false);

        Task<string> SendDocumentMessageAsync(
            string jid,
            byte[] documentBytes,
            string mimeType,
            string fileName,
            string caption = null,
            string explicitMessageId = null);

        Task<string> SendPinInChatMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey,
            bool pin,
            uint durationSeconds = 604800);

        /// <summary>Revokes a message for everyone (protocol DeleteContent).</summary>
        Task<string> SendDeleteMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey);

        /// <summary>Replaces the text of one of our own sent messages (protocol MessageEdit).</summary>
        Task<string> SendEditMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey,
            string newText);

        /// <summary>
        /// Baileys reactionMessage on <paramref name="targetKey"/>. Empty emoji removes.
        /// </summary>
        Task<string> SendReactionMessageAsync(
            string jid,
            global::Proto.MessageKey targetKey,
            string emoji);

        Task<string> RequestHistorySyncOnDemandAsync(
            string jid,
            string lastMsgId,
            bool lastMsgFromMe,
            long lastMsgTimestamp,
            int count,
            string explicitStanzaId = null);

        /// <param name="requestId">
        /// Identifies the request inside the chunks that answer it, which is what lets a caller
        /// tell its own history from whatever else the phone is sending. Different from the
        /// stanza id: that one only names the ack.
        /// </param>
        Task<string> RequestFullHistorySyncOnDemandAsync(string explicitStanzaId = null, string requestId = null);

        Task<string> RequestPlaceholderResendAsync(
            global::Proto.MessageKey messageKey,
            string explicitStanzaId = null);

        Task StoreTcTokenAsync(string jid, byte[] token, long? timestamp, long? senderTimestamp, string source);

        void RegisterJidAlias(string jidA, string jidB, string source, bool writeLog = true);

        void RegisterJidAliases(IDictionary<string, string> aliases, string source);
    }
}
