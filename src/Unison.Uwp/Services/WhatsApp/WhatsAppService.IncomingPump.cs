using System;
using System.Threading.Tasks;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Proto;
using Unison.WhatsAppClient.Messages;

namespace Unison.Uwp.Services.WhatsApp
{
    /// <summary>
    /// Offline-replay host port. The decrypted queue/drain live on the injected
    /// <see cref="IncomingMessagePump"/>; offline-replay flush ownership is <see cref="OfflineReplayFlush"/>.
    /// </summary>
    public partial class WhatsAppService
    {
        bool IOfflineReplayHost.IsActiveChat(string canonicalJid) => IsActiveChatJid(canonicalJid);

        bool IOfflineReplayHost.IsWindowVisible => IsAppWindowVisible;

        void IOfflineReplayHost.NoteCatchUpProgress(string reason) => _historyCatchUp.NoteFullHistoryCatchUpProgress(reason);

        void IOfflineReplayHost.SchedulePersist() => SchedulePersist();

        void IOfflineReplayHost.ReportFlushFailure(string reason, Exception error)
        {
            _diagnostics.RecordException(
                "messages",
                "offline-summary-apply-failed",
                error,
                "reason=" + reason);
        }

        void IOfflineReplayHost.CompleteFirstOfflineRelease(string reason)
        {
            PublishConnectionUpdateDispatch.Run(this, "synced");
            EnableScheduledPersist("offline completion (" + reason + ")");
            _ = _historyCatchUp.TryConsumeMessageStoreForceHistoryRepairAsync(reason);
        }
    }
}
