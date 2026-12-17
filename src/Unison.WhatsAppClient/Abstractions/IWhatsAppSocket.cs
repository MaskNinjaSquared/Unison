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

namespace Unison.WhatsAppClient.Abstractions
{
    public interface IWhatsAppSocket :
        IWireConnection,
        IMessageWireSocket,
        IGroupWireSocket,
        IChatAccountSocket,
        IChannelWireSocket,
        IHistoryWireSocket,
        IContactWireSocket,
        IAvatarSocket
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

        // -- Not on any slice ---------------------------------------------------

        /// <summary>Same flag as the slices; restated so the avatar slice does not make it ambiguous.</summary>
        new bool IsHandshakeComplete { get; }

        IKeyStore KeyStore { get; }

        Task<byte[]> DownloadAndDecryptMediaAsync(
            string url,
            string directPath,
            byte[] mediaKey,
            string mediaType,
            byte[] expectedFileEncSha256 = null);

        Task StoreTcTokenAsync(string jid, byte[] token, long? timestamp, long? senderTimestamp, string source);
    }
}
