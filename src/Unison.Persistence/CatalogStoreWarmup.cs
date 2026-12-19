using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Contracts;

namespace Unison.Persistence
{
    /// <summary>
    /// Opens the person, group-roster and chat stores in the background at startup so the
    /// first list paint does not pay for SQLite open + cache fill. Each store warms on its
    /// own; one failing does not stop the others.
    /// </summary>
    public sealed class CatalogStoreWarmup
    {
        private readonly IPersonStore _people;
        private readonly IGroupRosterStore _groupRosters;
        private readonly IChatStore _chats;

        public CatalogStoreWarmup(IPersonStore people, IGroupRosterStore groupRosters, IChatStore chats)
        {
            _people = people ?? throw new ArgumentNullException(nameof(people));
            _groupRosters = groupRosters ?? throw new ArgumentNullException(nameof(groupRosters));
            _chats = chats ?? throw new ArgumentNullException(nameof(chats));
        }

        /// <summary>Starts all three warms; completes when every one has finished or failed.</summary>
        public Task StartAsync() =>
            Task.WhenAll(
                WarmAsync("PersonStore", _people.InitializeAsync),
                WarmAsync("GroupRosterStore", _groupRosters.InitializeAsync),
                WarmAsync("ChatStore", async () =>
                {
                    await _chats.InitializeAsync().ConfigureAwait(false);
                    await _chats.WarmAsync().ConfigureAwait(false);
                }));

        private static async Task WarmAsync(string store, Func<Task> warm)
        {
            try
            {
                await warm().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[CatalogStoreWarmup] " + store + " warm failed: " + ex.Message);
            }
        }
    }
}
