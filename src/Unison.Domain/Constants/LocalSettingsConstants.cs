using System.Collections.Generic;
using Unison.Core.Models;

namespace Unison.Core.Constants
{
    /// <summary>
    /// Keys and defaults for <see cref="Contracts.ILocalSettings"/> (Giuraffe/Imgur style).
    /// </summary>
    public static class LocalSettingsConstants
    {
        public const string VerboseLoggingEnabled = "VerboseLoggingEnabled";
        public const string PersistentSessionLoggingEnabled = "PersistentSessionLoggingEnabled";
        public const string PinnedChatSnapshotMigration = "Unison.PinnedChatSnapshotMigration.v5.13";
        public const string LastHistoryBackfillUtc = "LastHistoryBackfillUtc";
        public const string LastFullHistoryRepairCompletedUtc = "LastFullHistoryRepairCompletedUtc";
        public const string LastFreshnessReconnectFallbackUtc = "LastFreshnessReconnectFallbackUtc";
        public const string SocketBrokerTaskRegistrationMarker = "SocketBrokerTaskRegistrationMarker";
        public const string ReconnectToastActive = "ReconnectToastActive";

        /// <summary>
        /// Blocks the background “Unison desconectado” toast (no linked account / logout in progress).
        /// Same key as Unison.Background BackgroundToastPresenter.
        /// </summary>
        public const string SuppressReconnectToast = "UnisonSuppressReconnectToast";

        /// <summary>Toast notifications for incoming messages (foreground).</summary>
        public const string NotificationsEnabled = "NotificationsEnabled";

        /// <summary>Toast (and missed Live Tile) for WhatsApp call alerts on the companion.</summary>
        public const string CallNotificationsEnabled = "CallNotificationsEnabled";

        /// <summary>
        /// Call ringtone (<see cref="Models.CallRingtone"/> as int). Default
        /// <see cref="Models.CallRingtone.WhatsApp"/> when missing or invalid.
        /// </summary>
        public const string CallRingtone = "CallRingtone";

        /// <summary>
        /// Live Tile / lock-screen audience (<see cref="LockScreenNotificationScope"/> as int).
        /// Default <see cref="LockScreenNotificationScope.All"/>.
        /// </summary>
        public const string LockScreenNotificationScope = "LockScreenNotificationScope";

        /// <summary>
        /// Toast allow-list as semicolon tokens: groups;direct;favorites.
        /// Default all three (see <see cref="Helpers.Notifications.NotificationFilterCodec.DefaultSerialized"/>).
        /// </summary>
        public const string NotificationFilter = "NotificationFilter";

        /// <summary>Chat-list line that reports synchronization. On by default.</summary>
        public const string ShowSyncStatus = "ShowSyncStatus";

        /// <summary>
        /// When true, opening a chat clears the local unread badge without sending read receipts
        /// or an app-state mark-read patch (stealth companion). Off by default so opens notify.
        /// </summary>
        public const string IconitoMode = "IconitoMode";

        /// <summary>
        /// Toast sound for 1:1 messages (<see cref="NotificationSound"/> as int).
        /// Same key string is read by Unison.Background.
        /// </summary>
        public const string MessageNotificationSound = "MessageNotificationSound";

        /// <summary>
        /// Toast sound for group messages (<see cref="NotificationSound"/> as int).
        /// Same key string is read by Unison.Background.
        /// </summary>
        public const string GroupNotificationSound = "GroupNotificationSound";

        /// <summary>Primary Live Tile updates.</summary>
        public const string LiveTilesEnabled = "LiveTilesEnabled";

        /// <summary>
        /// Glyph of the pinned Start tile (<see cref="Models.StartTileMark"/> stored as int).
        /// Default <see cref="Models.StartTileMark.Unison"/>.
        /// </summary>
        public const string StartTileMark = "StartTileMark";

        /// <summary>When true, the pinned Start tile uses a transparent plate instead of the accent color.</summary>
        public const string StartTileTransparent = "StartTileTransparent";

        /// <summary>
        /// LocationTracking extended execution keep-alive (Unogram pattern).
        /// Off by default — needs location capability / user consent.
        /// </summary>
        public const string LocationKeepAliveEnabled = "LocationKeepAliveEnabled";

        /// <summary>
        /// On a cold launch, adopt the socket the broker still holds instead of reconnecting.
        /// Off by default: the gate reads LocalFolder and <c>AllSockets</c> before TLS, which
        /// has hung Windows 10 Mobile cold starts before.
        /// </summary>
        public const string BrokerColdRestoreEnabled = "BrokerColdRestoreEnabled";

        /// <summary>
        /// Spike C: TimeTrigger left a pending catch-up. Foreground consumes on wake
        /// (EnsureConnected + FULL history). Same key string is written by Unison.Background.
        /// </summary>
        public const string PeriodicCatchUpPending = "PeriodicCatchUpPending";

        /// <summary>
        /// UTC ISO timestamp of the last periodic catch-up TimeTrigger tick (diagnostics).
        /// Empty until the first tick. Written by Unison.Background.
        /// </summary>
        public const string PeriodicCatchUpLastTickUtc = "PeriodicCatchUpLastTickUtc";

        /// <summary>
        /// Spike C2: UTC ISO heartbeat while the UWP process is alive and may hold the
        /// in-process socket (incl. LocationKeepAlive). Cleared on full suspend without
        /// keep-alive. Same key string is read by Unison.Background.
        /// </summary>
        public const string ForegroundAliveUtc = "ForegroundAliveUtc";

        /// <summary>
        /// Selected UI shell (<see cref="AppShell"/> stored as int). Default Unison.
        /// </summary>
        public const string SelectedShell = "SelectedShell";

        /// <summary>
        /// After shell change + restart, show a one-shot toast on next launch.
        /// </summary>
        public const string PendingShellAppliedToast = "PendingShellAppliedToast";

        /// <summary>
        /// Local MessageStore epoch (UUID). Wipe session rotates this so resync
        /// writes a fresh folder while the previous tree is deleted in background.
        /// </summary>
        public const string MessageStoreSyncId = "MessageStoreSyncId";

        /// <summary>
        /// One-shot: after abandoning legacy LocalFolder/Messages (no file migrate),
        /// request FULL_HISTORY_SYNC_ON_DEMAND on next connected session.
        /// </summary>
        public const string MessageStoreForceHistoryRepair = "MessageStoreForceHistoryRepair";

        /// <summary>
        /// Pipe-separated canonical JIDs with an in-flight session-open / tip-only
        /// HISTORY_SYNC_ON_DEMAND. Survives crash so the next connect can re-ask.
        /// Empty by default.
        /// </summary>
        public const string SessionOpenOnDemandPendingJids = "SessionOpenOnDemandPendingJids";

        /// <summary>
        /// Selected UI language (<see cref="AppLanguage"/> stored as int).
        /// Default <see cref="AppLanguage.System"/> (follow OS, else English resources).
        /// </summary>
        public const string SelectedLanguage = "SelectedLanguage";

        /// <summary>
        /// Message clock after local time-zone conversion (<see cref="Models.TimeFormat"/> stored as int).
        /// Default <see cref="Models.TimeFormat.Hours24"/>.
        /// </summary>
        public const string TimeFormat = "TimeFormat";

        /// <summary>
        /// When true, invalid session (401/revoked) clears local auth and returns to QR.
        /// Off by default — safer against false positives on flaky Mobile reconnects.
        /// </summary>
        public const string AutoUnlinkOnLogoutEnabled = "AutoUnlinkOnLogoutEnabled";

        /// <summary>
        /// Chat list column width in side-by-side (WideBoth) layout, in effective pixels.
        /// </summary>
        public const string ChatListPaneWidth = "ChatListPaneWidth";

        /// <summary>
        /// When true, 1:1 Unison chats are written to an app-owned Windows People list.
        /// Off by default — it copies phone numbers into the system contact store.
        /// </summary>
        public const string PublishContactsToWindowsEnabled = "PublishContactsToWindowsEnabled";

        /// <summary>WinRT <c>UserDataAccount.Id</c> for the Unison People export (Unigram x_user_data_account).</summary>
        public const string PublishWindowsUserDataAccountId = "PublishWindowsUserDataAccountId";

        /// <summary>WinRT contact list id on that account (Unigram x_contact_list).</summary>
        public const string PublishWindowsContactListId = "PublishWindowsContactListId";

        /// <summary>WinRT annotation list id on that account (Unigram x_annotation_list).</summary>
        public const string PublishWindowsAnnotationListId = "PublishWindowsAnnotationListId";

        /// <summary>
        /// Recently used sticker-box emoji glyphs (unit-separated string). Empty by default.
        /// </summary>
        public const string RecentEmojis = "RecentEmojis";

        /// <summary>
        /// WhatsApp Web client version triplet as <c>primary,secondary,tertiary</c>
        /// (Baileys <c>baileys-version.json</c>). Empty until first resolve/fetch; not a UI setting.
        /// </summary>
        public const string WaWebClientVersion = "WaWebClientVersion";

        public static IReadOnlyDictionary<string, object> Defaults { get; } =
            new Dictionary<string, object>
            {
                { VerboseLoggingEnabled, false },
                { PersistentSessionLoggingEnabled, false },
                { PinnedChatSnapshotMigration, false },
                { LastHistoryBackfillUtc, "" },
                { LastFullHistoryRepairCompletedUtc, "" },
                { LastFreshnessReconnectFallbackUtc, "" },
                { SocketBrokerTaskRegistrationMarker, "" },
                { ReconnectToastActive, false },
                { SuppressReconnectToast, false },
                { NotificationsEnabled, true },
                { CallNotificationsEnabled, true },
                { CallRingtone, (int)Models.CallRingtone.WhatsApp },
                { LockScreenNotificationScope, (int)Models.LockScreenNotificationScope.All },
                { NotificationFilter, "groups;direct;favorites" },
                { ShowSyncStatus, true },
                { IconitoMode, false },
                { MessageNotificationSound, (int)NotificationSound.SystemDefault },

                { GroupNotificationSound, (int)NotificationSound.SystemDefault },
                { LiveTilesEnabled, true },
                { StartTileMark, (int)Models.StartTileMark.Unison },
                { StartTileTransparent, false },
                { LocationKeepAliveEnabled, false },
                { BrokerColdRestoreEnabled, false },
                { PeriodicCatchUpPending, false },
                { PeriodicCatchUpLastTickUtc, "" },
                { ForegroundAliveUtc, "" },
                { AutoUnlinkOnLogoutEnabled, false },

                { SelectedShell, (int)AppShell.Unison },
                { SelectedLanguage, (int)AppLanguage.System },
                { TimeFormat, (int)Models.TimeFormat.Hours24 },
                { PendingShellAppliedToast, false },
                { MessageStoreSyncId, "" },
                { MessageStoreForceHistoryRepair, false },
                { SessionOpenOnDemandPendingJids, "" },
                { ChatListPaneWidth, ChatPaneLayoutConstants.DefaultListWidth },
                { PublishContactsToWindowsEnabled, false },
                { PublishWindowsUserDataAccountId, "" },
                { PublishWindowsContactListId, "" },
                { PublishWindowsAnnotationListId, "" },
                { RecentEmojis, "" },
                { WaWebClientVersion, "" }
            };
    }
}
