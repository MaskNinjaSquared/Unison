using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unison.Baileys.Client;
using Unison.Baileys.Crypto;
using Unison.Baileys.Protocol;
using Unison.Socket.Abstractions;
using Unison.Socket.Events;
using Unison.Socket.Session;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    /// <summary>
    /// Dispatch-chain stall metrics: health used to always see false/0 on the bridge.
    /// </summary>
    public sealed class ConnectionHandlerDispatchStallTests
    {
        [Fact]
        public async Task Queue_depth_and_stall_clear_when_the_handler_finishes()
        {
            var release = new TaskCompletionSource<bool>();
            var started = new TaskCompletionSource<bool>();
            var handler = CreateHandler();
            handler.Dispatcher.Register("iq", async _ =>
            {
                started.TrySetResult(true);
                await release.Task.ConfigureAwait(false);
            });

            InvokeQueueForDispatch(handler, IqNode("stall-1"));

            Assert.True(await WaitAsync(started.Task).ConfigureAwait(false));
            Assert.Equal(1, handler.QueuedNodeProcessingCount);
            Assert.False(handler.HasStalledNodeProcessing(TimeSpan.FromSeconds(75)));

            release.TrySetResult(true);
            await WaitUntilAsync(() => handler.QueuedNodeProcessingCount == 0).ConfigureAwait(false);
            Assert.False(handler.HasStalledNodeProcessing(TimeSpan.FromMilliseconds(1)));
            Assert.Equal("iq", handler.LastDispatchNodeTag);
            Assert.True(handler.LastDispatchDurationMs >= 0);
        }

        [Fact]
        public async Task Stall_is_true_when_work_is_older_than_the_limit()
        {
            var release = new TaskCompletionSource<bool>();
            var started = new TaskCompletionSource<bool>();
            var handler = CreateHandler();
            handler.Dispatcher.Register("iq", async _ =>
            {
                started.TrySetResult(true);
                await release.Task.ConfigureAwait(false);
            });

            InvokeQueueForDispatch(handler, IqNode("stall-2"));
            Assert.True(await WaitAsync(started.Task).ConfigureAwait(false));
            await Task.Delay(30).ConfigureAwait(false);

            Assert.True(handler.HasStalledNodeProcessing(TimeSpan.FromMilliseconds(10)));

            release.TrySetResult(true);
            await WaitUntilAsync(() => handler.QueuedNodeProcessingCount == 0).ConfigureAwait(false);
        }

        private static ConnectionHandler CreateHandler()
        {
            var auth = new AuthState
            {
                NoiseKey = CryptoUtils.GenerateKeyPair(),
                SignedIdentityKey = CryptoUtils.GenerateKeyPair(),
                RegistrationId = 1
            };
            return new ConnectionHandler(
                new NullTransport(),
                auth,
                new NullPayloadFactory(),
                new WaEventBuffer());
        }

        private static BinaryNode IqNode(string id)
        {
            return new BinaryNode(
                "iq",
                new Dictionary<string, string>
                {
                    ["id"] = id,
                    ["type"] = "get",
                    ["xmlns"] = "w:p"
                });
        }

        private static void InvokeQueueForDispatch(ConnectionHandler handler, BinaryNode node)
        {
            var method = typeof(ConnectionHandler).GetMethod(
                "QueueForDispatch",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(method);
            method.Invoke(handler, new object[] { node, false });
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

        private sealed class NullTransport : IWaTransport
        {
            public string Name => "null";
            public bool IsConnected => false;
            public bool IsOwnedByBroker => false;
            public string SocketId => "null";
            public event Func<object, WaTransportMessageEventArgs, Task> MessageReceived
            {
                add { }
                remove { }
            }
            public event EventHandler<WaTransportClosedEventArgs> Closed
            {
                add { }
                remove { }
            }
            public Task ConnectAsync(Uri uri, IDictionary<string, string> headers) => Task.CompletedTask;
            public Task SendAsync(byte[] data) => Task.CompletedTask;
            public Task CloseAsync(ushort code, string reason) => Task.CompletedTask;
            public Task<bool> TransferToBrokerAsync(string reason, Func<string, Task> beforeTransfer) =>
                Task.FromResult(false);
            public Task<bool> ReclaimFromBrokerAsync() => Task.FromResult(false);
            public Task<bool> AttachBrokerSocketAsync() => Task.FromResult(false);
            public void Dispose() { }
        }

        private sealed class NullPayloadFactory : IClientPayloadFactory
        {
            public Proto.ClientPayload Build(AuthState auth, SocketConfig config) =>
                new Proto.ClientPayload();
        }
    }
}
