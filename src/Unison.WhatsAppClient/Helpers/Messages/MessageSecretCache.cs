// =============================================================================
// MessageSecretCache
//
// Recent messageSecrets by message id, so a live edit arriving seconds after its
// original decrypts without waiting on the SQLite write. Bounded FIFO.
// =============================================================================
using System;
using System.Collections.Generic;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class MessageSecretCache
    {
        private readonly int _capacity;
        private readonly object _gate = new object();
        private readonly Dictionary<string, byte[]> _byId = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        private readonly Queue<string> _order = new Queue<string>();

        public MessageSecretCache(int capacity)
        {
            _capacity = capacity > 0 ? capacity : 1;
        }

        public void Put(string messageId, byte[] secret)
        {
            if (string.IsNullOrWhiteSpace(messageId) || secret == null || secret.Length == 0)
            {
                return;
            }

            string key = messageId.Trim();
            lock (_gate)
            {
                if (!_byId.ContainsKey(key))
                {
                    _order.Enqueue(key);
                    while (_order.Count > _capacity)
                    {
                        _byId.Remove(_order.Dequeue());
                    }
                }

                _byId[key] = secret;
            }
        }

        public byte[] Get(string messageId)
        {
            if (string.IsNullOrWhiteSpace(messageId))
            {
                return null;
            }

            lock (_gate)
            {
                byte[] secret;
                return _byId.TryGetValue(messageId.Trim(), out secret) ? secret : null;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _byId.Clear();
                _order.Clear();
            }
        }
    }
}
