namespace Unison.Background
{
    internal static class SocketBrokerConstants
    {
        public const string TaskName = "Unison WhatsApp Socket Activity";
        public const string TaskEntryPoint = "Unison.Background.WhatsAppSocketActivityTask";
        /// <summary>Spike C: TimeTrigger wakeup (no WA login in winmd — pending flag only).</summary>
        public const string PeriodicCatchUpTaskName = "Unison WhatsApp Periodic Catch-Up";
        public const string PeriodicCatchUpTaskEntryPoint =
            "Unison.Background.WhatsAppPeriodicCatchUpTask";
        /// <summary>UWP TimeTrigger floor is 15 minutes.</summary>
        public const uint PeriodicCatchUpMinutes = 15;
        /// <summary>Same key as LocalSettingsConstants.PeriodicCatchUpPending.</summary>
        public const string PeriodicCatchUpPendingKey = "PeriodicCatchUpPending";
        /// <summary>Same key as LocalSettingsConstants.PeriodicCatchUpLastTickUtc.</summary>
        public const string PeriodicCatchUpLastTickUtcKey = "PeriodicCatchUpLastTickUtc";
        /// <summary>Same key as LocalSettingsConstants.ForegroundAliveUtc.</summary>
        public const string ForegroundAliveUtcKey = "ForegroundAliveUtc";
        /// <summary>Same key as LocalSettingsConstants.LocationKeepAliveEnabled.</summary>
        public const string LocationKeepAliveEnabledKey = "LocationKeepAliveEnabled";
        public const string LegacySocketId = "UnisonWhatsAppSocketV67";
        public const string RegressionInProcessTaskName =
            "Unison WhatsApp Socket Activity InProcess v2";
        public const string RegressionInProcessSocketId =
            "UnisonWhatsAppSocketV672";
        public const string SocketIdPrefix = "UnisonWhatsAppSocketV673-";
        public const string BrokerFramePrefix = "broker-frame-";
        public const string BrokerFrameExtension = ".bin";
        public const string BrokerFrameCorruptExtension = ".corrupt";
        public const string BrokerFrameAckFile = "broker-frame-ack-v2.txt";
        public const string BrokerLogFile = "socket-broker.log";
        public const string OwnershipStateFile = "socket-broker-ownership-v673.json";
        public const string OwnershipLockFile = "socket-broker-ownership-v673.lock";
        public const string ReconnectRequestFile = "socket-broker-reconnect-v673.json";
        public const int MaximumWebSocketMessageBytes = 16 * 1024 * 1024;
        public const int MaximumJournalPayloadBytes =
            MaximumWebSocketMessageBytes + (64 * 1024);
        public const int JournalEnvelopeVersion = 2;
        public const int OwnershipStateVersion = 1;
    }
}
