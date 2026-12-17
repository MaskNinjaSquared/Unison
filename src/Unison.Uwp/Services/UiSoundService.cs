using System;
using System.Diagnostics;
using Unison.Core.Contracts;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Unison.Uwp.Services
{
    /// <summary>Plays packaged sound cues; failures are swallowed so UI never depends on audio.</summary>
    public sealed class UiSoundService : IUiSoundService
    {
        private const string CallRingtoneUri = "ms-appx:///Assets/Sounds/call_ringtone.m4a";
        private const string CallHangupUri = "ms-appx:///Assets/Sounds/call_hangup.wav";

        private MediaPlayer _effectsPlayer;
        private MediaPlayer _ringtonePlayer;
        private bool _ringtonePlaying;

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

                if (_ringtonePlayer == null)
                {
                    _ringtonePlayer = new MediaPlayer
                    {
                        AudioCategory = MediaPlayerAudioCategory.SoundEffects,
                        IsLoopingEnabled = true,
                        Volume = 1.0
                    };
                }

                _ringtonePlayer.Source = MediaSource.CreateFromUri(new Uri(CallRingtoneUri));
                _ringtonePlayer.Play();
                _ringtonePlaying = true;
            }
            catch (Exception ex)
            {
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
            }
        }

        public void PlayCallHangup()
        {
            StopCallRingtone();
            PlayEffect(CallHangupUri);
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
