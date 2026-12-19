// =============================================================================
// ConversationResyncOwner
//
// Owns IConversationResyncHost for HistoryFacade: wipe + resync and the cache
// wipe run on StartupMaintenanceHost; the app-state flag re-report is the
// transport's (the host supplies it).
// =============================================================================
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Models;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class ConversationResyncOwner : IConversationResyncHost
    {
        private readonly StartupMaintenanceHost _startup;
        private readonly Func<Task> _resyncAppStateFlags;

        /// <param name="resyncAppStateFlags">Re-reports every app-state collection on the live transport; no-op when there is none.</param>
        public ConversationResyncOwner(StartupMaintenanceHost startup, Func<Task> resyncAppStateFlags)
        {
            _startup = startup ?? throw new ArgumentNullException(nameof(startup));
            _resyncAppStateFlags = resyncAppStateFlags ?? throw new ArgumentNullException(nameof(resyncAppStateFlags));
        }

        public Task ResyncConversationsAsync(IProgress<ConversationResyncPhase> progress = null) =>
            _startup.ResyncConversationsAsync(progress);

        public Task ClearConversationCachesAsync() => _startup.ClearConversationCachesAsync();

        public async Task ResyncChatListAppStateFlagsAsync()
        {
            try
            {
                await (_resyncAppStateFlags() ?? Task.CompletedTask).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[WhatsAppService] ResyncChatListAppStateFlags failed: " + ex.Message);
            }
        }
    }
}
