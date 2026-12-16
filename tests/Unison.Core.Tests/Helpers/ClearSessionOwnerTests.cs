using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class ClearSessionOwnerTests
    {
        [Fact]
        public async Task Run_disconnects_wipes_and_raises_cleared()
        {
            var steps = new List<string>();
            var storage = new RecordingStorageWipe(steps);
            var owner = CreateOwner(storage, steps);

            await owner.RunAsync();

            Assert.Contains("disconnect", steps);
            Assert.Contains("messages", steps);
            Assert.Contains("cleared:False", steps);
            Assert.Contains("cleared:True", steps);
        }

        [Fact]
        public async Task Run_captures_live_keys_before_disconnect_and_clears_them_after_login_switch()
        {
            var steps = new List<string>();
            var owner = CreateOwner(new RecordingStorageWipe(steps), steps);

            await owner.RunAsync();

            int capture = steps.IndexOf("capture-keys");
            int disconnect = steps.IndexOf("disconnect");
            int loginSwitch = steps.IndexOf("cleared:False");
            int signal = steps.IndexOf("signal-keys");
            Assert.True(capture >= 0 && capture < disconnect);
            Assert.True(loginSwitch < signal);
        }

        [Fact]
        public async Task Run_clears_auth_before_disconnect_and_again_before_pairing()
        {
            var steps = new List<string>();
            var owner = CreateOwner(new RecordingStorageWipe(steps), steps);

            await owner.RunAsync();

            int firstAuth = steps.IndexOf("auth");
            int secondAuth = steps.LastIndexOf("auth");
            Assert.True(firstAuth < steps.IndexOf("disconnect"));
            Assert.True(secondAuth > firstAuth);
            Assert.True(secondAuth < steps.IndexOf("cleared:True"));
        }

        [Fact]
        public async Task Run_wipes_disk_and_notifications_after_pairing_restarts()
        {
            var steps = new List<string>();
            var owner = CreateOwner(new RecordingStorageWipe(steps), steps);

            await owner.RunAsync();

            int pairing = steps.IndexOf("cleared:True");
            Assert.True(steps.IndexOf("messages") > pairing);
            Assert.True(steps.IndexOf("roster") > pairing);
            Assert.True(steps.IndexOf("notifications") > steps.IndexOf("memory"));
        }

        private static ClearSessionOwner CreateOwner(ISessionStorageWipe storage, List<string> steps) =>
            new ClearSessionOwner(
                log: _ => { },
                storage: storage,
                suppressReconnectToast: () => steps.Add("suppress-toast"),
                nullAuthState: () => steps.Add("null-auth"),
                armFatalFlags: () => steps.Add("arm-fatal"),
                stopHealthMonitor: _ => steps.Add("stop-health"),
                disconnectSocket: () => steps.Add("disconnect"),
                resetSessionSignal: () => steps.Add("reset-signal"),
                raiseSessionClearedAsync: startPairing =>
                {
                    steps.Add("cleared:" + startPairing);
                    return Task.CompletedTask;
                },
                yieldAsync: () => Task.CompletedTask,
                dropSharedFlags: () => steps.Add("drop-shared"),
                allowPairing: () => steps.Add("allow-pairing"),
                clearMemoryAsync: () =>
                {
                    steps.Add("memory");
                    return Task.CompletedTask;
                });

        private sealed class RecordingStorageWipe : ISessionStorageWipe
        {
            private readonly List<string> _steps;

            public RecordingStorageWipe(List<string> steps)
            {
                _steps = steps;
            }

            public void CaptureLiveKeyStore() => _steps.Add("capture-keys");

            public void ClearReconnectRequiredToast() => _steps.Add("reconnect-toast");

            public Task ClearAuthAsync() => Record("auth");

            public Task ClearSignalKeysAsync() => Record("signal-keys");

            public Task ClearNoiseSessionAsync() => Record("noise");

            public Task WipeMessageStoreAsync() => Record("messages");

            public Task ClearGroupRosterAsync() => Record("roster");

            public void ClearNotifications() => _steps.Add("notifications");

            private Task Record(string step)
            {
                _steps.Add(step);
                return Task.CompletedTask;
            }
        }
    }
}
