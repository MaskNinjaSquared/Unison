using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Baileys.Protocol;
using Unison.Socket.Messages;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class OfflineNodeProcessorStallTests
    {
        [Fact]
        public async Task Stall_clears_when_handlers_keep_progressing()
        {
            var release = new TaskCompletionSource<bool>();
            var started = new TaskCompletionSource<bool>();
            var processor = new OfflineNodeProcessor(
                new Dictionary<OfflineNodeKind, Func<BinaryNode, Task>>
                {
                    [OfflineNodeKind.Message] = async _ =>
                    {
                        started.TrySetResult(true);
                        await release.Task.ConfigureAwait(false);
                    }
                },
                () => true);

            processor.Enqueue(OfflineNodeKind.Message, new BinaryNode("message"));
            Assert.True(await WaitAsync(started.Task).ConfigureAwait(false));
            Assert.True(processor.IsDraining);
            Assert.False(processor.HasStalled(TimeSpan.FromSeconds(75)));

            release.TrySetResult(true);
            await WaitUntilAsync(() => !processor.IsDraining).ConfigureAwait(false);
            Assert.False(processor.HasStalled(TimeSpan.FromMilliseconds(1)));
        }

        [Fact]
        public async Task Stall_is_true_when_a_handler_stops_making_progress()
        {
            var release = new TaskCompletionSource<bool>();
            var started = new TaskCompletionSource<bool>();
            var processor = new OfflineNodeProcessor(
                new Dictionary<OfflineNodeKind, Func<BinaryNode, Task>>
                {
                    [OfflineNodeKind.Message] = async _ =>
                    {
                        started.TrySetResult(true);
                        await release.Task.ConfigureAwait(false);
                    }
                },
                () => true);

            processor.Enqueue(OfflineNodeKind.Message, new BinaryNode("message"));
            Assert.True(await WaitAsync(started.Task).ConfigureAwait(false));
            await Task.Delay(30).ConfigureAwait(false);

            Assert.True(processor.HasStalled(TimeSpan.FromMilliseconds(10)));

            release.TrySetResult(true);
            await WaitUntilAsync(() => !processor.IsDraining).ConfigureAwait(false);
        }

        private static async Task<bool> WaitAsync(Task task)
        {
            Task finished = await Task.WhenAny(task, Task.Delay(2000)).ConfigureAwait(false);
            return ReferenceEquals(finished, task) && task.Status == TaskStatus.RanToCompletion;
        }

        private static async Task WaitUntilAsync(Func<bool> predicate)
        {
            for (int i = 0; i < 50; i++)
            {
                if (predicate())
                {
                    return;
                }

                await Task.Delay(20).ConfigureAwait(false);
            }

            Assert.True(predicate());
        }
    }
}
