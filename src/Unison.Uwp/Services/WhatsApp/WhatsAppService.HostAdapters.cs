using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Proto;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Unison.WhatsAppClient.Messages;

namespace Unison.Uwp.Services.WhatsApp
{
    public partial class WhatsAppService
    {
        /// <summary>
        /// Flush lock / idle timer / claim-drain owner (DI exposes
        /// <see cref="IPendingMessageFlushHost"/> from this instance).
        /// </summary>
        internal OfflineReplayFlush OfflineReplayFlush => _offlineReplayFlush;

        internal QrCodeWireOwner QrCodeWire => _qrCodeWire;

        internal AuthStateWireOwner AuthStateWire => _connectionSession.AuthStateWire;

        internal SessionInitializedOwner SessionInitializedWire => _connectionSession.SessionInitializedWire;

        internal SocketErrorOwner SocketErrorWire => _connectionSession.SocketErrorWire;

        internal ConnectionUpdateOwner ConnectionUpdateWire => _connectionSession.ConnectionUpdateWire;

        internal SocketFacadeWireOwner SocketFacadeWire => _socketFacadeWire;

        internal InboundWireNodeOwner InboundWireNode => _inboundWireNode;

        internal DecryptedMessageWireOwner DecryptedMessageWire => _decryptedMessageWire;

        internal HistorySyncWireOwner HistorySyncWire => _offlineReplayWire.HistorySyncWire;

        internal OfflineReplayReleaseOwner OfflineReplayReleaseWire => _offlineReplayWire.OfflineReplayRelease;

    }
}