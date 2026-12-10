using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unison.Voip.Engine.Relay.Sctp;
using Xunit;

namespace Unison.Core.Tests.Voip.Relay
{
    public sealed class QueuedByteTransportTests
    {
        [Fact]
        public void Send_returns_while_the_inner_send_is_blocked()
        {
            using (var inner = new GatedTransport())
            using (var queued = new QueuedByteTransport(inner))
            {
                queued.Send(new byte[] { 1 }, 0, 1);
                Assert.True(inner.Entered.Wait(TimeSpan.FromSeconds(2)));

                Task second = Task.Run(() => queued.Send(new byte[] { 2 }, 0, 1));

                Assert.True(second.Wait(TimeSpan.FromSeconds(1)));
                inner.Gate.Set();
            }
        }

        [Fact]
        public void Sends_reach_the_inner_transport_in_order()
        {
            using (var inner = new GatedTransport())
            using (var queued = new QueuedByteTransport(inner))
            {
                inner.Gate.Set();
                queued.Send(new byte[] { 9, 1, 9 }, 1, 1);
                queued.Send(new byte[] { 2 }, 0, 1);
                queued.Send(new byte[] { 3 }, 0, 1);

                Assert.True(inner.WaitForCount(3, TimeSpan.FromSeconds(2)));
                Assert.Equal(new byte[] { 1, 2, 3 }, inner.SentFirstBytes());
            }
        }

        [Fact]
        public void Drops_oldest_when_the_queue_is_full()
        {
            using (var inner = new GatedTransport())
            using (var queued = new QueuedByteTransport(inner, capacity: 2))
            {
                queued.Send(new byte[] { 0 }, 0, 1);
                Assert.True(inner.Entered.Wait(TimeSpan.FromSeconds(2)));
                for (byte i = 1; i <= 4; i++)
                {
                    queued.Send(new byte[] { i }, 0, 1);
                }

                inner.Gate.Set();

                Assert.True(inner.WaitForCount(3, TimeSpan.FromSeconds(2)));
                Assert.Equal(new byte[] { 0, 3, 4 }, inner.SentFirstBytes());
            }
        }

        [Fact]
        public async Task Receive_passes_through_to_the_inner_transport()
        {
            using (var inner = new GatedTransport())
            using (var queued = new QueuedByteTransport(inner))
            {
                inner.Inbound = new byte[] { 7 };

                byte[] packet = await queued.ReceiveAsync(CancellationToken.None);

                Assert.Equal(new byte[] { 7 }, packet);
            }
        }

        [Fact]
        public void Dispose_disposes_the_inner_transport_even_while_a_send_is_blocked()
        {
            var inner = new GatedTransport();
            var queued = new QueuedByteTransport(inner);
            queued.Send(new byte[] { 1 }, 0, 1);
            Assert.True(inner.Entered.Wait(TimeSpan.FromSeconds(2)));

            Task dispose = Task.Run(() => queued.Dispose());

            Assert.True(dispose.Wait(TimeSpan.FromSeconds(3)));
            Assert.True(inner.Disposed);
            inner.Gate.Set();
        }

        private sealed class GatedTransport : IByteTransport
        {
            private readonly List<byte[]> _sent = new List<byte[]>();

            public ManualResetEventSlim Gate { get; } = new ManualResetEventSlim(false);

            public ManualResetEventSlim Entered { get; } = new ManualResetEventSlim(false);

            public byte[] Inbound { get; set; }

            public bool Disposed { get; private set; }

            public void Send(byte[] data, int offset, int length)
            {
                Entered.Set();
                Gate.Wait();
                var copy = new byte[length];
                Buffer.BlockCopy(data, offset, copy, 0, length);
                lock (_sent)
                {
                    _sent.Add(copy);
                    Monitor.PulseAll(_sent);
                }
            }

            public Task<byte[]> ReceiveAsync(CancellationToken cancellationToken) => Task.FromResult(Inbound);

            public bool WaitForCount(int count, TimeSpan timeout)
            {
                DateTime deadline = DateTime.UtcNow + timeout;
                lock (_sent)
                {
                    while (_sent.Count < count)
                    {
                        TimeSpan left = deadline - DateTime.UtcNow;
                        if (left <= TimeSpan.Zero || !Monitor.Wait(_sent, left))
                        {
                            return _sent.Count >= count;
                        }
                    }

                    return true;
                }
            }

            public byte[] SentFirstBytes()
            {
                lock (_sent)
                {
                    var bytes = new byte[_sent.Count];
                    for (int i = 0; i < _sent.Count; i++)
                    {
                        bytes[i] = _sent[i][0];
                    }

                    return bytes;
                }
            }

            public void Dispose()
            {
                Disposed = true;
            }
        }
    }
}
