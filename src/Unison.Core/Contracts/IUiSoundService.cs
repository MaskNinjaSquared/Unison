namespace Unison.Core.Contracts
{
    /// <summary>Short UI sound effects (voice-note chrome, sent cue, call ring/hangup).</summary>
    public interface IUiSoundService
    {
        void PlayMessageSent();

        void PlayVoiceNoteStart();

        void PlayVoiceNoteStop();

        void PlayVoiceNoteError();

        /// <summary>Looping inbound/outbound ring (WhatsApp Desktop ringtone).</summary>
        void StartCallRingtone();

        void StopCallRingtone();

        /// <summary>One-shot cue when a call ends.</summary>
        void PlayCallHangup();
    }
}
