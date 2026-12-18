using Unison.Core.Constants;
using Unison.Core.Helpers.Calls;
using Unison.Core.Models;
using Unison.Core.Tests.Persistence;
using Xunit;

namespace Unison.Core.Tests.Helpers.Calls
{
    public class CallRingtonePreferenceTests
    {
        [Fact]
        public void Resolve_missing_key_defaults_to_WhatsApp()
        {
            var settings = new MemoryLocalSettings();
            settings.Remove(LocalSettingsConstants.CallRingtone);

            Assert.Equal(CallRingtone.WhatsApp, CallRingtonePreference.Resolve(settings));
        }

        [Fact]
        public void Resolve_null_settings_defaults_to_WhatsApp()
        {
            Assert.Equal(CallRingtone.WhatsApp, CallRingtonePreference.Resolve(null));
        }

        [Fact]
        public void Resolve_invalid_int_defaults_to_WhatsApp()
        {
            var settings = new MemoryLocalSettings();
            settings.Set(LocalSettingsConstants.CallRingtone, 99);

            Assert.Equal(CallRingtone.WhatsApp, CallRingtonePreference.Resolve(settings));
        }

        [Fact]
        public void Resolve_maps_stored_members()
        {
            var settings = new MemoryLocalSettings();
            settings.Set(LocalSettingsConstants.CallRingtone, (int)CallRingtone.WhatsApp);
            Assert.Equal(CallRingtone.WhatsApp, CallRingtonePreference.Resolve(settings));

            settings.Set(LocalSettingsConstants.CallRingtone, (int)CallRingtone.WindowsDefault);
            Assert.Equal(CallRingtone.WindowsDefault, CallRingtonePreference.Resolve(settings));
        }
    }
}
