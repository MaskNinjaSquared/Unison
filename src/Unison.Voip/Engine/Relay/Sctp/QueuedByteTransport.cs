// =============================================================================
// QueuedByteTransport
//
// Hands SCTP sends to one dedicated writer thread. The DTLS/UDP send under it is
// synchronous; a stalled datagram write must not freeze the RTP, SRTCP and
// keepalive loops or the SCTP reader (its SACKs), which all share this path.
// Real-time media: when the writer falls behind, the oldest packets go first.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Unison.Voip.Engine.Relay.Sctp
{
    public sealed class QueuedByteTransport : IByteTransport
    {
        public const int DefaultCapacity = 256;

        private static readonly TimeSpan WriterJoinTimeout = TimeSpan.FromSeconds(1);

        private readonly IByteTransport _inner;
        private readonly int _capacity;
        private readonly Queue<byte[]> _pending = new Queue<byte[]>();
        private readonly Thread _writer;
        private bool _closed;

        public QueuedByteTransport(IByteTransport inner, int capacity = DefaultCapacity)
        {
            if (capacity < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }

            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _capacity = capacity;
            _writer = new Thread(WriteLoop) { IsBackground = true, Name = "relay-sctp-writer" };
            _writer.Start();
        }

        public void Send(byte[] data, int offset, int length)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            var copy = new byte[length];
            Buffer.BlockCopy(data, offset, copy, 0, length);
            lock (_pending)
            {
                if (_closed)
                {
                    return;
                }

                while (_pending.Count >= _capacity)
                {
                    _pending.Dequeue();
                }

                _pending.Enqueue(copy);
                Monitor.Pulse(_pending);
            }
        }

        public Task<byte[]> ReceiveAsync(CancellationToken cancellationToken) =>
            _inner.ReceiveAsync(cancellationToken);

        public void Dispose()
        {
            lock (_pending)
            {
                if (_closed)
                {
                    return;
                }

                _closed = true;
                _pending.Clear();
                Monitor.PulseAll(_pending);
            }

            // Disposing the inner transport is what unblocks a writer stuck in Send.
            _inner.Dispose();
            _writer.Join(WriterJoinTimeout);
        }

        private void WriteLoop()
        {
            while (true)
            {
                byte[] next;
                lock (_pending)
                {
                    while (_pending.Count == 0 && !_closed)
                    {
                        Monitor.Wait(_pending);
                    }

                    if (_closed)
                    {
                        return;
                    }

                    next = _pending.Dequeue();
                }

                try
                {
                    _inner.Send(next, 0, next.Length);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (Exception)
                {
                    // One failed datagram must not end the writer; SCTP treats it as loss.
                }
            }
        }
    }
}
