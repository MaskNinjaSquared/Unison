// =============================================================================
// BackgroundMessageWebSocketTransport
//
// Minimal IWaTransport for Spike C2 TimeTrigger silent connect. No broker
// transfer/reclaim — short-lived MessageWebSocket only.
// =============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Unison.Socket.Abstractions;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;
using Windows.Web;

namespace Unison.Background
{
    internal sealed class BackgroundMessageWebSocketTransport : IWaTransport
    {
        private MessageWebSocket _socket;
        private DataWriter _writer;
        private bool _connected;
        private int _connectCompleted;
        private TaskCompletionSource<bool> _connectAborted;
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _receiveOrder = new SemaphoreSlim(1, 1);
        private bool _disposed;

        public string Name => "MessageWebSocket-bg-silent";
        public bool IsConnected => _connected;
        public bool IsOwnedByBroker => false;
        public string SocketId => string.Empty;

        public event Func<object, WaTransportMessageEventArgs, Task> MessageReceived;
        public event EventHandler<WaTransportClosedEventArgs> Closed;

        /// <summary>Raised with raw WS bytes before the session handler (journal hook).</summary>
        public event Func<byte[], Task> RawFrameReceived;

        public async Task ConnectAsync(Uri uri, IDictionary<string, string> headers)
        {
            if (uri == null)
            {
                throw new ArgumentNullException(nameof(uri));
            }

            _socket = new MessageWebSocket();
            _socket.Control.MessageType = SocketMessageType.Binary;
            try
            {
                _socket.Control.MaxMessageSize = 4 * 1024 * 1024;
            }
            catch
            {
            }

            ApplyRequestHeaders(headers);
            _socket.MessageReceived += OnMessageReceived;
            _socket.Closed += OnClosed;

            var aborted = new TaskCompletionSource<bool>();
            _connectAborted = aborted;
            Task connect = _socket.ConnectAsync(uri).AsTask();
            Task winner = await Task.WhenAny(connect, aborted.Task).ConfigureAwait(false);
            if (!ReferenceEquals(winner, connect))
            {
                throw new IOException(
                    "MessageWebSocket connection aborted before connect completed");
            }

            await connect.ConfigureAwait(false);
            Interlocked.Exchange(ref _connectCompleted, 1);
            _writer = new DataWriter(_socket.OutputStream);
            _connected = true;
        }

        public async Task SendAsync(byte[] data)
        {
            if (!_connected || _writer == null)
            {
                throw new InvalidOperationException("Transport is not connected");
            }

            await _sendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                _writer.WriteBytes(data ?? new byte[0]);
                await _writer.StoreAsync().AsTask().ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public Task CloseAsync(ushort code, string reason)
        {
            _connected = false;
            try
            {
                _socket?.Close(code, reason ?? string.Empty);
            }
            catch
            {
            }

            return Task.CompletedTask;
        }

        public Task<bool> TransferToBrokerAsync(string reason, Func<string, Task> beforeTransfer)
        {
            return Task.FromResult(false);
        }

        public Task<bool> ReclaimFromBrokerAsync()
        {
            return Task.FromResult(false);
        }

        public Task<bool> AttachBrokerSocketAsync()
        {
            return Task.FromResult(false);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connected = false;
            if (_socket != null)
            {
                try
                {
                    _socket.MessageReceived -= OnMessageReceived;
                    _socket.Closed -= OnClosed;
                }
                catch
                {
                }
            }

            try
            {
                _writer?.Dispose();
            }
            catch
            {
            }

            try
            {
                _socket?.Dispose();
            }
            catch
            {
            }

            _writer = null;
            _socket = null;
            _sendLock.Dispose();
            _receiveOrder.Dispose();
        }

        private void ApplyRequestHeaders(IDictionary<string, string> headers)
        {
            if (_socket == null || headers == null)
            {
                return;
            }

            foreach (var pair in headers)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null)
                {
                    continue;
                }

                try
                {
                    _socket.SetRequestHeader(pair.Key, pair.Value);
                }
                catch
                {
                }
            }
        }

        private async void OnMessageReceived(
            MessageWebSocket sender,
            MessageWebSocketMessageReceivedEventArgs args)
        {
            try
            {
                byte[] bytes;
                using (DataReader reader = args.GetDataReader())
                {
                    uint length = reader.UnconsumedBufferLength;
                    if (length == 0)
                    {
                        return;
                    }

                    bytes = new byte[length];
                    reader.ReadBytes(bytes);
                }

                byte[] payload = bytes;
                _ = Task.Run(async () =>
                {
                    await _receiveOrder.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        Func<byte[], Task> raw = RawFrameReceived;
                        if (raw != null)
                        {
                            await raw(payload).ConfigureAwait(false);
                        }

                        await RaiseMessageReceivedAsync(payload).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        await BrokerLog.AppendAsync(
                            "silent-connect",
                            "frame-failed: " + ex.Message).ConfigureAwait(false);
                    }
                    finally
                    {
                        _receiveOrder.Release();
                    }
                });
            }
            catch (Exception ex)
            {
                WebErrorStatus status = WebErrorStatus.Unknown;
                try
                {
                    status = WebSocketError.GetStatus(ex.HResult);
                }
                catch
                {
                }

                _connected = false;
                AbortSocket("receive-aborted:" + status);
                Closed?.Invoke(
                    this,
                    new WaTransportClosedEventArgs
                    {
                        Code = 1006,
                        Reason = "MessageWebSocket receive failure: " + status,
                        Error = ex
                    });
            }
        }

        private void OnClosed(IWebSocket sender, WebSocketClosedEventArgs args)
        {
            _connected = false;
            if (Interlocked.CompareExchange(ref _connectCompleted, 0, 0) == 0)
            {
                _connectAborted?.TrySetResult(true);
            }

            Closed?.Invoke(
                this,
                new WaTransportClosedEventArgs
                {
                    Code = args.Code,
                    Reason = args.Reason
                });
        }

        private void AbortSocket(string reason)
        {
            MessageWebSocket socket = _socket;
            if (socket == null)
            {
                return;
            }

            _connectAborted?.TrySetResult(true);
            try
            {
                socket.MessageReceived -= OnMessageReceived;
                socket.Closed -= OnClosed;
            }
            catch
            {
            }

            try
            {
                socket.Dispose();
            }
            catch
            {
            }

            if (ReferenceEquals(_socket, socket))
            {
                _socket = null;
            }
        }

        private async Task RaiseMessageReceivedAsync(byte[] data)
        {
            Func<object, WaTransportMessageEventArgs, Task> handler = MessageReceived;
            if (handler == null)
            {
                return;
            }

            var args = new WaTransportMessageEventArgs { Data = data };
            foreach (Delegate subscriber in handler.GetInvocationList())
            {
                var asyncHandler = subscriber as Func<object, WaTransportMessageEventArgs, Task>;
                if (asyncHandler != null)
                {
                    await asyncHandler(this, args).ConfigureAwait(false);
                }
            }
        }
    }
}
