using System.Threading.Tasks;
using Proto;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class HistorySyncWireOwnerTests
    {
        [Fact]
        public void Fatal_session_skips_apply()
        {
            bool applied = false;
            var owner = new HistorySyncWireOwner(
                fatalSessionEnded: () => true,
                hasAuthState: () => true,
                writeBegin: (_, __) => { },
                writeEnd: (_, __) => { },
                apply: _ =>
                {
                    applied = true;
                    return Task.CompletedTask;
                });

            owner.Run(new HistorySync());

            Assert.False(applied);
        }

        [Fact]
        public async Task Ready_session_applies_chunk()
        {
            var applied = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var owner = new HistorySyncWireOwner(
                fatalSessionEnded: () => false,
                hasAuthState: () => true,
                writeBegin: (_, __) => { },
                writeEnd: (_, __) => { },
                apply: _ =>
                {
                    applied.TrySetResult(true);
                    return Task.CompletedTask;
                });

            owner.Run(new HistorySync());

            Task finished = await Task.WhenAny(applied.Task, Task.Delay(5000));
            Assert.Same(applied.Task, finished);
        }
    }
}
