using System;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class MediaDownloadGateTests
    {
        [Fact]
        public async Task Mobile_lets_one_download_through_at_a_time()
        {
            var gate = new MediaDownloadGate(() => true);

            await gate.WaitAsync();
            Task second = gate.WaitAsync();

            Assert.False(second.IsCompleted);
            gate.Release();
            await second;
        }

        [Fact]
        public async Task Desktop_lets_three_downloads_through()
        {
            var gate = new MediaDownloadGate(() => false);

            await gate.WaitAsync();
            await gate.WaitAsync();
            await gate.WaitAsync();
            Task fourth = gate.WaitAsync();

            Assert.False(fourth.IsCompleted);
            gate.Release();
            await fourth;
        }

        [Fact]
        public void Device_probe_is_read_once_on_first_wait()
        {
            int probes = 0;
            var gate = new MediaDownloadGate(() => { probes++; return false; });

            Assert.Equal(0, probes);
            gate.WaitAsync().Wait();
            gate.Release();
            gate.WaitAsync().Wait();

            Assert.Equal(1, probes);
        }

        [Fact]
        public void Rejects_a_missing_device_probe()
        {
            Assert.Throws<ArgumentNullException>(() => new MediaDownloadGate(null));
        }
    }
}
