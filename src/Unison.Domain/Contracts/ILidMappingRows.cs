// =============================================================================
// ILidMappingRows
//
// Durable PN <-> LID key/value rows. The Socket ILidMappingStorage contract is
// the same shape; WhatsAppClient adapts one onto the other so the SQLite table
// can live in Persistence without a protocol reference.
// =============================================================================
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Unison.Core.Contracts
{
    public interface ILidMappingRows
    {
        /// <summary>Missing keys are left out of the result; an unknown key is never an error.</summary>
        Task<IDictionary<string, string>> GetAsync(IEnumerable<string> keys);

        /// <summary>Every row. Tests and diagnostics only: a full load hung Mobile cold boot.</summary>
        Task<IDictionary<string, string>> GetAllAsync();

        /// <summary>Newest forward pairs, excluding <c>_reverse</c> index rows.</summary>
        Task<IDictionary<string, string>> GetRecentForwardPairsAsync(int maxPairs);

        /// <summary>Writes every pair in one transaction, overwriting existing keys.</summary>
        Task SetAsync(IDictionary<string, string> values);
    }
}
