using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Core.Models;

namespace Unison.Core.Contracts
{
    /// <summary>
    /// Write-ahead log for the incoming pump. The socket acks a message before the app has
    /// stored it, so every decrypted message is written here on its way into the pump and
    /// removed once the pump has handed it on to the pending-incoming journal.
    /// </summary>
    public interface IIncomingIntakeJournal
    {
        /// <summary>Highest sequence appended by this process; 0 before the first append.</summary>
        long LastSequence { get; }

        /// <summary>Stamps the record with this process's session and the next sequence.</summary>
        long Append(IncomingIntakeRecord record);

        Task FlushAsync();

        /// <summary>Records left by earlier processes, one per message id.</summary>
        Task<List<IncomingIntakeRecord>> LoadPreviousAsync();

        /// <summary>Drops this process's records up to and including <paramref name="sequence"/>.</summary>
        Task RemoveHandedOffAsync(long sequence);

        /// <summary>Drops every record written by an earlier process.</summary>
        Task RemovePreviousAsync();
    }
}
