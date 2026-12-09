using System;
using System.Collections.Concurrent;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unison.Voip.Engine.Relay;
using Unison.Voip.Engine.Relay.Sctp;
using Xunit;

namespace Unison.Core.Tests.Voip.Relay
{
    public sealed class SctpAssociationTests
    {
        [Fact]
        public void Crc32c_matches_empty_and_known_vector()
        {
            // RFC 3720 appendix B style empty / "123456789" Castagnoli checks.
            Assert.Equal(0u, SctpCrc32c.Compute(new byte[0], 0, 0));
            Assert.Equal(0xE3069283u, SctpCrc32c.Compute(Encoding.ASCII.GetBytes("123456789"), 0, 9));
        }

        [Fact]
        public async Task Client_and_server_handshake_then_exchange_binary_datachannel_messages()
        {
            MemoryBytePipe.Pair pipes = MemoryBytePipe.Create();
            var server = new SctpAssociation(pipes.Right, isClient: false);
            var client = new SctpAssociation(pipes.Left, isClient: true);

            Task serverReady = server.AcceptAsync(CancellationToken.None);
            await client.ConnectAsync(CancellationToken.None);
            await serverReady;

            DataChannel clientDc = client.OpenDataChannel(0, RelayPacketClassifier.DataChannelLabel);
            DataChannel serverDc = server.OpenDataChannel(0, RelayPacketClassifier.DataChannelLabel);

            byte[] payload = { 0x00, 0x01, 0x02, 0x03, 0x04 };
            await clientDc.SendAsync(payload, CancellationToken.None);

            byte[] got = await serverDc.ReceiveAsync(CancellationToken.None);
            Assert.Equal(payload, got);

            await serverDc.SendAsync(Encoding.ASCII.GetBytes("pong"), CancellationToken.None);
            byte[] back = await clientDc.ReceiveAsync(CancellationToken.None);
            Assert.Equal(Encoding.ASCII.GetBytes("pong"), back);

            client.Dispose();
            server.Dispose();
        }

        [Fact]
        public void Encode_init_has_common_header_and_init_chunk()
        {
            byte[] packet = SctpPacket.EncodeInit(
                sourcePort: 5000,
                destPort: 5000,
                initiateTag: 0x11223344,
                aRwnd: 262144,
                outboundStreams: 16,
                inboundStreams: 16,
                initialTsn: 1);

            Assert.True(packet.Length >= 12 + 20);
            Assert.Equal(5000, (packet[0] << 8) | packet[1]);
            Assert.Equal(5000, (packet[2] << 8) | packet[3]);
            Assert.Equal(0, packet[4]); // verification tag 0 on INIT
            Assert.Equal(0, packet[5]);
            Assert.Equal(0, packet[6]);
            Assert.Equal(0, packet[7]);
            Assert.Equal(SctpChunkType.Init, packet[12]);
        }

        [Fact]
        public void Encode_init_advertises_forward_tsn_in_supported_extensions()
        {
            byte[] packet = SctpPacket.EncodeInit(5000, 5000, 0x11223344, 262144, 16, 16, 1);

            SctpChunk init = Single(packet, SctpChunkType.Init);

            Assert.Contains(SctpChunkType.ForwardTsn, SupportedExtensions(init.Value));
            Assert.True(HasParam(init.Value, 16, 0xC000));
        }

        [Fact]
        public void Encode_init_ack_keeps_cookie_and_advertises_forward_tsn()
        {
            byte[] packet = SctpPacket.EncodeInitAck(5000, 5000, 1, 2, 262144, 16, 16, 100, new byte[] { 1, 2, 3, 4, 5 });

            SctpChunk initAck = Single(packet, SctpChunkType.InitAck);
            byte[] cookie;

            Assert.True(SctpPacket.TryReadInitAckCookie(initAck.Value, out cookie));
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, cookie);
            Assert.Contains(SctpChunkType.ForwardTsn, SupportedExtensions(initAck.Value));
            Assert.True(HasParam(initAck.Value, 16, 0xC000));
        }

        private static bool HasParam(byte[] value, int offset, ushort type)
        {
            while (offset + 4 <= value.Length)
            {
                ushort length = SctpPacket.ReadUInt16(value, offset + 2);
                if (SctpPacket.ReadUInt16(value, offset) == type)
                {
                    return true;
                }

                if (length < 4)
                {
                    return false;
                }

                offset += (length + 3) & ~3;
            }

            return false;
        }

        [Fact]
        public async Task Client_sends_media_data_unordered()
        {
            var peer = new ScriptedTransport();
            ClientHandshake handshake = await ClientHandshake.RunAsync(peer);
            DataChannel dc = handshake.Client.OpenDataChannel(0, RelayPacketClassifier.DataChannelLabel);

            await dc.SendAsync(new byte[] { 1 }, CancellationToken.None);

            SctpChunk data = peer.Next(SctpChunkType.Data);
            Assert.Equal(0x04, data.Flags & 0x04);
            handshake.Client.Dispose();
        }

        [Fact]
        public async Task Sack_gap_is_skipped_with_forward_tsn_instead_of_retransmitted()
        {
            var peer = new ScriptedTransport();
            ClientHandshake handshake = await ClientHandshake.RunAsync(peer);
            DataChannel dc = handshake.Client.OpenDataChannel(0, RelayPacketClassifier.DataChannelLabel);
            for (byte i = 0; i < 3; i++)
            {
                await dc.SendAsync(new[] { i }, CancellationToken.None);
                peer.Next(SctpChunkType.Data);
            }

            uint first = handshake.ClientInitialTsn;
            peer.Inject(Sack(handshake.ClientTag, cumulativeTsnAck: first, gapStart: 2, gapEnd: 2));

            SctpChunk forward = peer.Next(SctpChunkType.ForwardTsn);
            Assert.Equal(first + 2, SctpPacket.ReadUInt32(forward.Value, 0));
            handshake.Client.Dispose();
        }

        [Fact]
        public async Task Forward_tsn_from_peer_advances_cumulative_ack()
        {
            var peer = new ScriptedTransport();
            var server = new SctpAssociation(peer, isClient: false);
            Task accepted = server.AcceptAsync(CancellationToken.None);
            peer.Inject(SctpPacket.EncodeInit(5000, 5000, 0x01020304, 262144, 16, 16, 1000));
            SctpChunk initAck = peer.Next(SctpChunkType.InitAck);
            byte[] cookie;
            Assert.True(SctpPacket.TryReadInitAckCookie(initAck.Value, out cookie));
            peer.Inject(SctpPacket.EncodeCookieEcho(5000, 5000, SctpPacket.ReadUInt32(initAck.Value, 0), cookie));
            peer.Next(SctpChunkType.CookieAck);
            await accepted;

            peer.Inject(SctpPacket.EncodeForwardTsn(5000, 5000, SctpPacket.ReadUInt32(initAck.Value, 0), 1010));

            SctpChunk sack = peer.Next(SctpChunkType.Sack);
            Assert.Equal(1010u, SctpPacket.ReadUInt32(sack.Value, 0));
            server.Dispose();
        }

        private static byte[] Sack(uint verificationTag, uint cumulativeTsnAck, ushort gapStart, ushort gapEnd)
        {
            var value = new byte[16];
            SctpPacket.WriteUInt32(value, 0, cumulativeTsnAck);
            SctpPacket.WriteUInt32(value, 4, 262144);
            SctpPacket.WriteUInt16(value, 8, 1);
            SctpPacket.WriteUInt16(value, 10, 0);
            SctpPacket.WriteUInt16(value, 12, gapStart);
            SctpPacket.WriteUInt16(value, 14, gapEnd);
            return SctpPacket.Encode(5000, 5000, verificationTag, new SctpChunk { Type = SctpChunkType.Sack, Value = value });
        }

        private static byte[] SupportedExtensions(byte[] initValue)
        {
            int offset = 16;
            while (offset + 4 <= initValue.Length)
            {
                ushort type = SctpPacket.ReadUInt16(initValue, offset);
                ushort length = SctpPacket.ReadUInt16(initValue, offset + 2);
                if (type == 0x8008)
                {
                    var types = new byte[length - 4];
                    Buffer.BlockCopy(initValue, offset + 4, types, 0, types.Length);
                    return types;
                }

                offset += (length + 3) & ~3;
            }

            return new byte[0];
        }

        internal static SctpChunk Single(byte[] packet, byte type)
        {
            var copy = (byte[])packet.Clone();
            ushort src;
            ushort dst;
            uint tag;
            System.Collections.Generic.List<SctpChunk> chunks;
            Assert.True(SctpPacket.TryParse(copy, out src, out dst, out tag, out chunks));
            return chunks.Find(c => c.Type == type);
        }

        private sealed class ClientHandshake
        {
            public SctpAssociation Client { get; private set; }

            public uint ClientTag { get; private set; }

            public uint ClientInitialTsn { get; private set; }

            public static async Task<ClientHandshake> RunAsync(ScriptedTransport peer)
            {
                var client = new SctpAssociation(peer, isClient: true);
                Task connected = client.ConnectAsync(CancellationToken.None);
                SctpChunk init = peer.Next(SctpChunkType.Init);
                uint clientTag = SctpPacket.ReadUInt32(init.Value, 0);
                peer.Inject(SctpPacket.EncodeInitAck(
                    5000, 5000, clientTag, 0xAABBCCDD, 262144, 16, 16, 100, new byte[] { 1, 2, 3, 4 }));
                peer.Next(SctpChunkType.CookieEcho);
                peer.Inject(SctpPacket.EncodeCookieAck(5000, 5000, clientTag));
                await connected;
                return new ClientHandshake
                {
                    Client = client,
                    ClientTag = clientTag,
                    ClientInitialTsn = SctpPacket.ReadUInt32(init.Value, 12)
                };
            }
        }
    }

    /// <summary>Test plays the remote SCTP endpoint packet by packet.</summary>
    internal sealed class ScriptedTransport : IByteTransport
    {
        private readonly BlockingCollection<byte[]> _sent = new BlockingCollection<byte[]>();
        private readonly BlockingCollection<byte[]> _inbox = new BlockingCollection<byte[]>();
        private readonly CancellationTokenSource _closed = new CancellationTokenSource();

        public void Inject(byte[] packet) => _inbox.Add(packet);

        public SctpChunk Next(byte type)
        {
            byte[] packet;
            while (_sent.TryTake(out packet, TimeSpan.FromSeconds(2)))
            {
                SctpChunk chunk = SctpAssociationTests.Single(packet, type);
                if (chunk != null)
                {
                    return chunk;
                }
            }

            throw new TimeoutException("No SCTP chunk type " + type + " was sent.");
        }

        public void Send(byte[] data, int offset, int length)
        {
            var copy = new byte[length];
            Buffer.BlockCopy(data, offset, copy, 0, length);
            _sent.Add(copy);
        }

        public Task<byte[]> ReceiveAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token))
                {
                    try
                    {
                        return _inbox.Take(linked.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return null;
                    }
                }
            });
        }

        public void Dispose() => _closed.Cancel();
    }

    /// <summary>In-memory duplex for SCTP without DTLS.</summary>
    internal sealed class MemoryBytePipe : IByteTransport
    {
        private readonly ConcurrentQueue<byte[]> _inbox = new ConcurrentQueue<byte[]>();
        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
        private readonly CancellationTokenSource _closed = new CancellationTokenSource();
        private MemoryBytePipe _peer;

        public static Pair Create()
        {
            var left = new MemoryBytePipe();
            var right = new MemoryBytePipe();
            left._peer = right;
            right._peer = left;
            return new Pair(left, right);
        }

        public sealed class Pair
        {
            public Pair(IByteTransport left, IByteTransport right)
            {
                Left = left;
                Right = right;
            }

            public IByteTransport Left { get; }

            public IByteTransport Right { get; }
        }

        public void Send(byte[] data, int offset, int length)
        {
            var copy = new byte[length];
            Buffer.BlockCopy(data, offset, copy, 0, length);
            _peer._inbox.Enqueue(copy);
            _peer._signal.Release();
        }

        public async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken)
        {
            if (_closed.IsCancellationRequested)
            {
                return null;
            }

            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(
                       cancellationToken, _closed.Token))
            {
                try
                {
                    await _signal.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_closed.IsCancellationRequested)
                {
                    return null;
                }
            }

            byte[] next;
            return _inbox.TryDequeue(out next) ? next : null;
        }

        public void Dispose()
        {
            if (!_closed.IsCancellationRequested)
            {
                _closed.Cancel();
            }
        }
    }
}
