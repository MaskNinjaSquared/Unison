using System;
using System.Diagnostics;
using Unison.Core.Contracts;
using Unison.Core.Helpers.Calls;
using Unison.Core.Models;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Unison.Uwp.Services
{
    /// <summary>Plays packaged sound cues; failures are swallowed so UI never depends on audio.</summary>
    public sealed class UiSoundService : IUiSoundService
    {
        private const string CallHangupUri = "ms-appx:///Assets/Sounds/call_hangup.wav";

        private readonly ILocalSettings _localSettings;
        private MediaPlayer _effectsPlayer;
        private MediaPlayer _ringtonePlayer;
        private bool _ringtonePlaying;
        private string _ringtoneUri;

        public UiSoundService(ILocalSettings localSettings)
        {
            _localSettings = localSettings;
        }

        /// <summary>Unigram <c>Assets/Audio/sent.mp3</c> — short cue after a successful send.</summary>
        public void PlayMessageSent() => PlayEffect("ms-appx:///Assets/Sounds/message_sent.mp3");

        public void PlayVoiceNoteStart() => PlayEffect("ms-appx:///Assets/Sounds/voice_note_start.wav");

        public void PlayVoiceNoteStop() => PlayEffect("ms-appx:///Assets/Sounds/voice_note_stop.wav");

        public void PlayVoiceNoteError() => PlayEffect("ms-appx:///Assets/Sounds/voice_note_error.wav");

        public void StartCallRingtone()
        {
            try
            {
                if (_ringtonePlaying)
                {
                    return;
                }

                EnsureRingtonePlayer();
                string uri = ResolveRingtoneUri();
                _ringtoneUri = uri;
                _ringtonePlayer.Source = MediaSource.CreateFromUri(new Uri(uri));
                _ringtonePlayer.Play();
                _ringtonePlaying = true;
            }
            catch (Exception ex)
            {
                _ringtonePlaying = false;
                // Do not fall back to WhatsApp when WindowsDefault was chosen — honor preference.
                Debug.WriteLine("[UiSoundService] Ringtone start failed: " + ex.Message);
            }
        }

        public void StopCallRingtone()
        {
            try
            {
                if (_ringtonePlayer != null)
                {
                    _ringtonePlayer.Pause();
                    _ringtonePlayer.Source = null;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[UiSoundService] Ringtone stop failed: " + ex.Message);
            }
            finally
            {
                _ringtonePlaying = false;
                _ringtoneUri = null;
            }
        }

        public void PlayCallHangup()
        {
            StopCallRingtone();
            PlayEffect(CallHangupUri);
        }

        private void EnsureRingtonePlayer()
        {
            if (_ringtonePlayer != null)
            {
                return;
            }

            // Media (not SoundEffects): W10M / 15063 ducks or silences SoundEffects while
            // the call UI / VoipPhoneCall stack is up; voice notes already use Media.
            _ringtonePlayer = new MediaPlayer
            {
                AudioCategory = MediaPlayerAudioCategory.Media,
                IsLoopingEnabled = true,
                Volume = 1.0
            };
            try
            {
                _ringtonePlayer.RealTimePlayback = true;
                _ringtonePlayer.CommandManager.IsEnabled = false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[UiSoundService] Ringtone player options: " + ex.Message);
            }

            _ringtonePlayer.MediaFailed += OnRingtoneMediaFailed;
        }

        private void OnRingtoneMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        {
            string failedUri = _ringtoneUri;
            _ringtonePlaying = false;
            Debug.WriteLine(
                "[UiSoundService] Ringtone MediaFailed: " +
                (args != null ? args.ErrorMessage : "unknown") +
                "; uri=" + (failedUri ?? "?"));

            // ms-winsoundevent is toast-only on Mobile — fall through to packaged Windows stand-in.
            if (string.Equals(
                    failedUri,
                    CallRingtonePreference.WindowsLoopingCallUri,
                    StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    _ringtoneUri = CallRingtonePreference.WindowsPackagedAssetUri;
                    sender.Source = MediaSource.CreateFromUri(
                        new Uri(CallRingtonePreference.WindowsPackagedAssetUri));
                    sender.Play();
                    _ringtonePlaying = true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[UiSoundService] Windows packaged ringtone failed: " + ex.Message);
                }
            }
        }

        private string ResolveRingtoneUri()
        {
            CallRingtone choice = CallRingtonePreference.Resolve(_localSettings);
            if (choice != CallRingtone.WindowsDefault)
            {
                return CallRingtonePreference.WhatsAppAssetUri;
            }

            // Desktop MediaPlayer often accepts winsoundevent; Mobile needs the packaged wav.
            // Prefer packaged first so 15063 rings without waiting for MediaFailed.
            return CallRingtonePreference.WindowsPackagedAssetUri;
        }

        private void PlayEffect(string uri)
        {
            try
            {
                if (_effectsPlayer == null)
                {
                    _effectsPlayer = new MediaPlayer
                    {
                        AudioCategory = MediaPlayerAudioCategory.SoundEffects,
                        IsLoopingEnabled = false,
                        Volume = 1.0
                    };
                }

                _effectsPlayer.Source = MediaSource.CreateFromUri(new Uri(uri));
                _effectsPlayer.Play();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[UiSoundService] Play failed: " + ex.Message);
            }
        }
    }
}
