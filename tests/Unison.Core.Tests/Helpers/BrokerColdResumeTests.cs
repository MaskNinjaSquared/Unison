using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Unison.Baileys.Client;
using Unison.Baileys.Crypto;
using Unison.Baileys.Protocol;
using Unison.Socket.Abstractions;
using Unison.Socket.Events;
using Unison.Socket.Session;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    /// <summary>
    /// Cold restore adopts a socket the broker held before the process died. It may only
    /// report the session open after the server answered a ping over the restored Noise state.
    /// </summary>
    public sealed class BrokerColdResumeTests
    {
        private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(400);

        [Fact]
        public async Task Resume_is_live_only_after_the_server_answers_the_ping()
        {
            var keys = NoiseKeys.Create();
            var transport = new BrokerSocketTransport(keys.Server(), answerPings: true);
            var events = new RecordingEventBus();
            var handler = CreateHandler(transport, events);

            bool resumed = await handler.ResumeFromBrokerAsync(keys.Client(), TimeSpan.FromSeconds(5));

            Assert.True(resumed);
            Assert.True(handler.IsConnected);
            Assert.Equal(1, transport.PingsAnswered);
            Assert.False(events.Emitted(ConnectionStatus.Close));
        }

        [Fact]
        public async Task Resume_gives_up_quietly_when_the_ping_goes_unanswered()
        {
            var keys = NoiseKeys.Create();
            var transport = new BrokerSocketTransport(keys.Server(), answerPings: false);
            var events = new RecordingEventBus();
            var handler = CreateHandler(transport, events);

            bool resumed = await handler.ResumeFromBrokerAsync(keys.Client(), ShortTimeout);

            Assert.False(resumed);
            Assert.False(handler.IsConnected);
            Assert.True(transport.Closed);
            Assert.False(events.Emitted(ConnectionStatus.Close));
        }

        [Fact]
        public async Task Resume_does_not_ping_when_the_broker_socket_is_gone()
        {
            var keys = NoiseKeys.Create();
            var transport = new BrokerSocketTransport(keys.Server(), answerPings: true, attachSucceeds: false);
            var handler = CreateHandler(transport, new RecordingEventBus());

            bool resumed = await handler.ResumeFromBrokerAsync(keys.Client(), ShortTimeout);

            Assert.False(resumed);
            Assert.Equal(0, transport.FramesSent);
        }

        [Fact]
        public async Task Resume_refuses_a_state_that_is_not_an_established_session()
        {
            var keys = NoiseKeys.Create();
            var transport = new BrokerSocketTransport(keys.Server(), answerPings: true);
            var handler = CreateHandler(transport, new RecordingEventBus());
            NoiseSessionState unfinished = keys.Client();
            unfinished.IsFinished = false;

            bool resumed = await handler.ResumeFromBrokerAsync(unfinished, ShortTimeout);

            Assert.False(resumed);
            Assert.False(transport.AttachAttempted);
        }

        [Fact]
        public async Task Session_reports_open_after_a_live_resume()
        {
            var keys = NoiseKeys.Create();
            var transport = new BrokerSocketTransport(keys.Server(), answerPings: true);
            var events = new RecordingEventBus();
            var session = new WhatsAppSession(transport, NewAuth(), payloadFactory: new NullPayloadFactory(), events: events);
            int opened = 0;
            session.Opened += () =>
            {
                opened++;
                return Task.CompletedTask;
            };

            bool resumed = await session.ResumeFromBrokerAsync(keys.Client(), TimeSpan.FromSeconds(5));

            Assert.True(resumed);
            Assert.True(events.Emitted(ConnectionStatus.Open));
            Assert.Equal(1, opened);
        }

        [Fact]
        public async Task Session_never_reports_open_after_a_dead_resume()
        {
            var keys = NoiseKeys.Create();
            var transport = new BrokerSocketTransport(keys.Server(), answerPings: false);
            var events = new RecordingEventBus();
            var session = new WhatsAppSession(transport, NewAuth(), payloadFactory: new NullPayloadFactory(), events: events);

            bool resumed = await session.ResumeFromBrokerAsync(keys.Client(), ShortTimeout);

            Assert.False(resumed);
            Assert.False(events.Emitted(ConnectionStatus.Open));
            Assert.False(events.Emitted(ConnectionStatus.Close));
        }

        private static ConnectionHandler CreateHandler(IWaTransport transport, IWaEventBus events)
        {
            return new ConnectionHandler(transport, NewAuth(), new NullPayloadFactory(), events);
        }

        private static AuthState NewAuth()
        {
            return new AuthState
            {
                NoiseKey = CryptoUtils.GenerateKeyPair(),
                SignedIdentityKey = CryptoUtils.GenerateKeyPair(),
                RegistrationId = 1
            };
        }

        private sealed class NoiseKeys
        {
            private byte[] _clientToServer;
            private byte[] _serverToClient;

            public static NoiseKeys Create()
            {
                return new NoiseKeys
                {
                    _clientToServer = RandomKey(),
                    _serverToClient = RandomKey()
                };
            }

            public NoiseSessionState Client() => State(_clientToServer, _serverToClient);

            public NoiseSessionState Server() => State(_serverToClient, _clientToServer);

            private static NoiseSessionState State(byte[] encrypt, byte[] decrypt)
            {
                return new NoiseSessionState
                {
                    Hash = new byte[0],
                    Salt = new byte[0],
                    EncryptionKey = (byte[])encrypt.Clone(),
                    DecryptionKey = (byte[])decrypt.Clone(),
                    IsFinished = true,
                    SentIntro = true
                };
            }

            private static byte[] RandomKey()
            {
                var key = new byte[32];
                using (var rng = RandomNumberGenerator.Create())
                {
                    rng.GetBytes(key);
                }

                return key;
            }
        }

        /// <summary>The broker-held socket, with the server's end of the Noise channel behind it.</summary>
        private sealed class BrokerSocketTransport : IWaTransport
        {
            private readonly NoiseHandler _server;
            private readonly bool _answerPings;
            private readonly bool _attachSucceeds;
            private bool _connected;

            public BrokerSocketTransport(NoiseSessionState serverState, bool answerPings, bool attachSucceeds = true)
            {
                _server = new NoiseHandler(CryptoUtils.GenerateKeyPair());
                _server.ImportState(serverState);
                _answerPings = answerPings;
                _attachSucceeds = attachSucceeds;
            }

            public bool AttachAttempted { get; private set; }
            public bool Closed { get; private set; }
            public int FramesSent { get; private set; }
            public int PingsAnswered { get; private set; }

            public string Name => "broker-test";
            public bool IsConnected => _connected;
            public bool IsOwnedByBroker => false;
            public string SocketId => "test";

            public event Func<object, WaTransportMessageEventArgs, Task> MessageReceived;
            public event EventHandler<WaTransportClosedEventArgs> TransportClosed;

            event EventHandler<WaTransportClosedEventArgs> IWaTransport.Closed
            {
                add { TransportClosed += value; }
                remove { TransportClosed -= value; }
            }

            public Task<bool> AttachBrokerSocketAsync()
            {
                AttachAttempted = true;
                _connected = _attachSucceeds;
                return Task.FromResult(_attachSucceeds);
            }

            public async Task SendAsync(byte[] data)
            {
                FramesSent++;
                if (!_answerPings)
                {
                    return;
                }

                BinaryNode ping = null;
                await _server.DecodeFrame(data, frame =>
                {
                    ping = BinaryDecoder.Decode(frame);
                    return Task.CompletedTask;
                });
                if (ping == null || ping.GetAttribute("xmlns") != "w:p")
                {
                    return;
                }

                var pong = new BinaryNode(
                    "iq",
                    new Dictionary<string, string>
                    {
                        ["id"] = ping.GetAttribute("id"),
                        ["type"] = "result",
                        ["from"] = "s.whatsapp.net"
                    });
                byte[] frameOut = _server.EncodeFrame(new BinaryEncoder().Encode(pong));
                PingsAnswered++;
                _ = Task.Run(() => MessageReceived?.Invoke(this, new WaTransportMessageEventArgs { Data = frameOut }));
            }

            public Task CloseAsync(ushort code, string reason)
            {
                Closed = true;
                _connected = false;
                return Task.CompletedTask;
            }

            public Task ConnectAsync(Uri uri, IDictionary<string, string> headers) => Task.CompletedTask;
            public Task<bool> TransferToBrokerAsync(string reason, Func<string, Task> beforeTransfer) => Task.FromResult(false);
            public Task<bool> ReclaimFromBrokerAsync() => Task.FromResult(false);
            public void Dispose() { }
        }

        private sealed class RecordingEventBus : IWaEventBus
        {
            private readonly List<object> _payloads = new List<object>();

            public bool Emitted(ConnectionStatus status)
            {
                lock (_payloads)
                {
                    return _payloads.OfType<ConnectionUpdate>().Any(u => u.Connection == status);
                }
            }

            public bool IsBuffering => false;

            public Task<bool> EmitAsync(WaEventKind kind, object payload)
            {
                lock (_payloads)
                {
                    _payloads.Add(payload);
                }

                return Task.FromResult(false);
            }

            public IDisposable Process(Func<WaEventBatch, Task> handler) => new Nothing();
            public void Buffer() { }
            public Task<bool> FlushAsync() => Task.FromResult(false);
            public Task RunBufferedAsync(Func<Task> work) => work();
            public Task<T> RunBufferedAsync<T>(Func<Task<T>> work) => work();
            public void RegisterMerger(IWaEventMerger merger) { }
            public void Destroy() { }

            private sealed class Nothing : IDisposable
            {
                public void Dispose() { }
            }
        }

        private sealed class NullPayloadFactory : IClientPayloadFactory
        {
            public Proto.ClientPayload Build(AuthState auth, SocketConfig config) => new Proto.ClientPayload();
        }
    }
}
