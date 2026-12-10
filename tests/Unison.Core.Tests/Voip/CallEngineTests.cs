using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unison.Voip.Engine;
using Unison.Voip.Engine.Relay;
using Xunit;

namespace Unison.Core.Tests.Voip
{
    public sealed class CallEngineTests
    {
        [Fact]
        public void Inbound_starts_ringing_and_is_not_media_ready()
        {
            var engine = new CallEngine("c1", inbound: true);

            Assert.Equal(CallEnginePhase.Ringing, engine.Phase);
            Assert.False(engine.IsMediaReady);
        }

        [Fact]
        public void MarkMediaReady_flips_ready_and_may_elevate_phase()
        {
            var engine = new CallEngine("c1", inbound: false);
            Assert.Equal(CallEnginePhase.Connecting, engine.Phase);
            Assert.False(engine.IsMediaReady);

            engine.MarkMediaReady();

            Assert.True(engine.IsMediaReady);
            Assert.Equal(CallEnginePhase.Active, engine.Phase);
        }

        [Fact]
        public void MarkConnecting_moves_an_inbound_ring_to_connecting()
        {
            var engine = new CallEngine("c1", inbound: true);

            engine.MarkConnecting();

            Assert.Equal(CallEnginePhase.Connecting, engine.Phase);
        }

        [Fact]
        public async Task Media_loop_stopping_on_its_own_raises_MediaLost()
        {
            var engine = new CallEngine("c1", inbound: false);
            int lost = 0;
            engine.MediaLost = () => Interlocked.Increment(ref lost);

            Assert.True(engine.StartRelayMedia(new ClosedPipe(), new RelayMediaConfig()));

            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            while (Volatile.Read(ref lost) == 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }

            Assert.Equal(1, Volatile.Read(ref lost));
            engine.Hangup();
        }

        [Fact]
        public async Task Hangup_does_not_raise_MediaLost()
        {
            var engine = new CallEngine("c1", inbound: false);
            int lost = 0;
            engine.MediaLost = () => Interlocked.Increment(ref lost);

            Assert.True(engine.StartRelayMedia(new HoldingPipe(), HoldingConfig()));
            engine.Hangup();
            await Task.Delay(150);

            Assert.Equal(0, Volatile.Read(ref lost));
        }

        [Fact]
        public void OnRelayHint_stores_trimmed_value()
        {
            var engine = new CallEngine("c1", inbound: false);

            engine.OnRelayHint("  1.2.3.4:3478  ");

            Assert.Equal("1.2.3.4:3478", engine.RelayHint);
        }

        [Fact]
        public void Hangup_ends_and_blocks_further_work()
        {
            var engine = new CallEngine("c1", inbound: true);
            engine.Hangup();

            Assert.Equal(CallEnginePhase.Ended, engine.Phase);
            Assert.Throws<InvalidOperationException>(() => engine.MarkActive());
        }

        private static RelayMediaConfig HoldingConfig() =>
            new RelayMediaConfig
            {
                CallId = "call-1",
                SelfLid = "12345:0@lid",
                PeerLid = "67890:0@lid",
                CallKey = new byte[32],
                RelayKey = new byte[] { 1, 2, 3, 4 },
                RelayTokens = new List<byte[]> { new byte[] { 9 } },
                Endpoints =
                {
                    new RelayMediaEndpoint
                    {
                        Ipv4 = "157.240.226.133",
                        Port = 3478,
                        TokenId = 0,
                        IsFna = true
                    }
                }
            };

        private sealed class ClosedPipe : IRelayMediaPipe
        {
            public Task SendAsync(byte[] data, CancellationToken cancellationToken) => Task.CompletedTask;

            public Task<byte[]> RecvAsync(CancellationToken cancellationToken) => Task.FromResult<byte[]>(null);

            public void Dispose()
            {
            }
        }

        private sealed class HoldingPipe : IRelayMediaPipe
        {
            public Task SendAsync(byte[] data, CancellationToken cancellationToken) => Task.CompletedTask;

            public Task<byte[]> RecvAsync(CancellationToken cancellationToken)
            {
                var done = new TaskCompletionSource<byte[]>();
                cancellationToken.Register(() => done.TrySetResult(null));
                return done.Task;
            }

            public void Dispose()
            {
            }
        }
    }
}
