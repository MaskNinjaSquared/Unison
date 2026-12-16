// =============================================================================
// LidMappingStorageAdapter
//
// Socket ILidMappingStorage over the Core ILidMappingRows port (SQLite table in
// Unison.Persistence).
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Socket.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class LidMappingStorageAdapter : ILidMappingStorage
    {
        private readonly ILidMappingRows _rows;

        public LidMappingStorageAdapter(ILidMappingRows rows)
        {
            _rows = rows ?? throw new ArgumentNullException(nameof(rows));
        }

        public Task<IDictionary<string, string>> GetAsync(IEnumerable<string> keys) => _rows.GetAsync(keys);

        public Task<IDictionary<string, string>> GetAllAsync() => _rows.GetAllAsync();

        public Task<IDictionary<string, string>> GetRecentForwardPairsAsync(int maxPairs) =>
            _rows.GetRecentForwardPairsAsync(maxPairs);

        public Task SetAsync(IDictionary<string, string> values) => _rows.SetAsync(values);
    }
}
