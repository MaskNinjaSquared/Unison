namespace Unison.Core.Models
{
    /// <summary>
    /// Ringtone for WhatsApp calls (in-app MediaPlayer + VoipCallCoordinator wake).
    /// Persisted as int under <see cref="Constants.LocalSettingsConstants.CallRingtone"/>.
    /// Never renumber existing members — installed devices already store the ints.
    /// Missing / invalid values resolve to <see cref="WhatsApp"/>.
    /// </summary>
    public enum CallRingtone
    {
        /// <summary>Packaged WhatsApp Desktop ringtone (<c>Assets/Sounds/call_ringtone.m4a</c>).</summary>
        WhatsApp = 0,

        /// <summary>
        /// Windows default: in-app uses packaged <c>windows_call_ringtone.wav</c>
        /// (W10M cannot play <c>ms-winsoundevent</c> via MediaPlayer);
        /// system wake passes <c>ringtone: null</c> to VoipCallCoordinator.
        /// </summary>
        WindowsDefault = 1
    }
}
