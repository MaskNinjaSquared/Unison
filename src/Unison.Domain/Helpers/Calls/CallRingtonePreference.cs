// =============================================================================
// CallRingtonePreference
//
// Resolves the call ringtone setting. Invalid / missing LocalSettings → WhatsApp.
// =============================================================================
using System;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Models;

namespace Unison.Core.Helpers.Calls
{
    /// <summary>Reads <see cref="LocalSettingsConstants.CallRingtone"/> with a safe default.</summary>
    public static class CallRingtonePreference
    {
        /// <summary>Packaged WhatsApp Desktop ringtone used for in-app ring and system wake Uri.</summary>
        public const string WhatsAppAssetUri = "ms-appx:///Assets/Sounds/call_ringtone.m4a";

        /// <summary>
        /// Official looping call cue (toast / some Desktop MediaPlayer hosts).
        /// Not reliable as a MediaPlayer source on W10M — prefer
        /// <see cref="WindowsPackagedAssetUri"/> for in-app playback.
        /// </summary>
        public const string WindowsLoopingCallUri = "ms-winsoundevent:Notification.Looping.Call";

        /// <summary>
        /// Packaged stand-in for WindowsDefault in-app ring. W10M MediaPlayer cannot play
        /// <see cref="WindowsLoopingCallUri"/> (toast-schema only).
        /// </summary>
        public const string WindowsPackagedAssetUri = "ms-appx:///Assets/Sounds/windows_call_ringtone.wav";

        public static CallRingtone Resolve(ILocalSettings settings)
        {
            if (settings == null)
            {
                return CallRingtone.WhatsApp;
            }

            int raw = settings.Get<int>(LocalSettingsConstants.CallRingtone);
            return Enum.IsDefined(typeof(CallRingtone), raw)
                ? (CallRingtone)raw
                : CallRingtone.WhatsApp;
        }
    }
}
