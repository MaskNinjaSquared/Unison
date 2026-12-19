// =============================================================================
// UwpCallVideoRenderer
//
// Peer H.264 Annex-B → MediaStreamSource → MediaElement (Sup CallVideo remote
// path; pure C#). The host attaches MediaElement; this class owns the source.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.UI.Xaml.Controls;

using Unison.Voip.Abstractions;

namespace Unison.Uwp.Services.Calls
{
    /// <summary>Host video sink — peer Annex-B → MediaStreamSource → MediaElement.</summary>
    public sealed class UwpCallVideoRenderer : ICallVideoSink
    {
        private readonly object _gate = new object();
        private readonly Queue<VideoFrame> _queue = new Queue<VideoFrame>();
        private const int MaxQueuedFrames = 8;

        private MediaElement _element;
        private MediaStreamSource _source;
        private MediaStreamSourceSampleRequestDeferral _deferral;
        private MediaStreamSourceSampleRequest _pendingRequest;
        private int _width;
        private int _height;
        private bool _opened;
        private bool _opening;
        private bool _disposed;
        private long _firstFrameTicks = -1;
        private Action<string> _log;

        /// <summary>Optional diagnostics sink (call journal).</summary>
        public Action<string> Log
        {
            get => _log;
            set => _log = value;
        }

        private sealed class VideoFrame
        {
            public byte[] AnnexB;
            public TimeSpan Timestamp;
            public TimeSpan Duration;
        }

        public void Attach(MediaElement element)
        {
            if (element == null)
            {
                throw new ArgumentNullException(nameof(element));
            }

            lock (_gate)
            {
                _element = element;
            }
        }

        /// <summary>Call on the element's UI thread (presenter host detach).</summary>
        public void Detach()
        {
            lock (_gate)
            {
                if (_element != null)
                {
                    try
                    {
                        _element.Source = null;
                    }
                    catch
                    {
                    }
                }

                _element = null;
                TeardownSourceLocked();
            }
        }

        public void WriteAccessUnit(byte[] annexB, int? rotationTurns = null) =>
            PushAccessUnit(annexB, 640, 480, TimeSpan.FromMilliseconds(66));

        /// <summary>
        /// Enqueue one Annex-B access unit. Opens the MediaStreamSource on the
        /// first IDR once width/height are known (pass from SPS or a default).
        /// </summary>
        public void PushAccessUnit(byte[] annexB, int width, int height, TimeSpan duration)
        {
            if (annexB == null || annexB.Length == 0 || _disposed)
            {
                return;
            }

            if (width <= 0)
            {
                width = 640;
            }

            if (height <= 0)
            {
                height = 480;
            }

            MediaElement openOn = null;
            lock (_gate)
            {
                if (!_opened && !_opening)
                {
                    // Wait for an IDR so the decoder gets SPS/PPS first.
                    if (!IsIdr(annexB) || _element == null)
                    {
                        return;
                    }

                    _opening = true;
                    openOn = _element;
                }

                if (_queue.Count >= MaxQueuedFrames)
                {
                    _queue.Clear();
                }

                long now = DateTime.UtcNow.Ticks;
                if (_firstFrameTicks < 0)
                {
                    _firstFrameTicks = now;
                }

                _queue.Enqueue(new VideoFrame
                {
                    AnnexB = annexB,
                    Timestamp = TimeSpan.FromTicks(now - _firstFrameTicks),
                    Duration = duration.Ticks > 0 ? duration : TimeSpan.FromMilliseconds(66)
                });

                if (_opened)
                {
                    TryFulfillLocked();
                }
            }

            if (openOn != null)
            {
                // SetMediaStreamSource is UI-affine (RPC_E_WRONG_THREAD from the relay thread).
                _ = openOn.Dispatcher.RunAsync(
                    Windows.UI.Core.CoreDispatcherPriority.Normal,
                    () => OpenOnUi(openOn, width, height));
            }
        }

        private void OpenOnUi(MediaElement element, int width, int height)
        {
            lock (_gate)
            {
                _opening = false;
                if (_disposed || !ReferenceEquals(element, _element) || _opened)
                {
                    return;
                }

                try
                {
                    OpenLocked(width, height);
                    Note("renderer opened " + width + "x" + height);
                    TryFulfillLocked();
                }
                catch (Exception ex)
                {
                    Note("renderer open failed — " + ex.GetType().Name + ": " + ex.Message);
                    TeardownSourceLocked();
                }
            }
        }

        private void Note(string line)
        {
            try
            {
                _log?.Invoke(line);
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Detach();
        }

        private void OpenLocked(int width, int height)
        {
            _width = width;
            _height = height;
            VideoEncodingProperties props = VideoEncodingProperties.CreateH264();
            props.Width = (uint)width;
            props.Height = (uint)height;
            var descriptor = new VideoStreamDescriptor(props);
            _source = new MediaStreamSource(descriptor);
            _source.BufferTime = TimeSpan.Zero;
            _source.Starting += OnStarting;
            _source.SampleRequested += OnSampleRequested;
            _source.Closed += OnClosed;
            if (_element != null)
            {
                _element.RealTimePlayback = true;
                _element.SetMediaStreamSource(_source);
            }

            _opened = true;
        }

        private void TeardownSourceLocked()
        {
            if (_source != null)
            {
                _source.Starting -= OnStarting;
                _source.SampleRequested -= OnSampleRequested;
                _source.Closed -= OnClosed;
                _source = null;
            }

            CompleteDeferralLocked();
            _queue.Clear();
            _opened = false;
            _opening = false;
            _firstFrameTicks = -1;
        }

        private void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
        {
            args.Request.SetActualStartPosition(TimeSpan.Zero);
        }

        private void OnClosed(MediaStreamSource sender, MediaStreamSourceClosedEventArgs args)
        {
            lock (_gate)
            {
                CompleteDeferralLocked();
            }
        }

        private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            lock (_gate)
            {
                _pendingRequest = args.Request;
                if (_queue.Count == 0)
                {
                    _deferral = args.Request.GetDeferral();
                    return;
                }

                ServeLocked(args.Request);
            }
        }

        private void TryFulfillLocked()
        {
            if (_pendingRequest == null || _queue.Count == 0)
            {
                return;
            }

            ServeLocked(_pendingRequest);
            CompleteDeferralLocked();
            _pendingRequest = null;
        }

        private void ServeLocked(MediaStreamSourceSampleRequest request)
        {
            VideoFrame frame = _queue.Dequeue();
            var sample = MediaStreamSample.CreateFromBuffer(
                frame.AnnexB.AsBuffer(),
                frame.Timestamp);
            sample.Duration = frame.Duration;
            sample.KeyFrame = IsIdr(frame.AnnexB);
            request.Sample = sample;
        }

        private void CompleteDeferralLocked()
        {
            if (_deferral != null)
            {
                _deferral.Complete();
                _deferral = null;
            }
        }

        private static bool IsIdr(byte[] annexB)
        {
            if (annexB == null)
            {
                return false;
            }

            for (int i = 0; i + 4 < annexB.Length; i++)
            {
                bool sc4 = annexB[i] == 0 && annexB[i + 1] == 0 &&
                           annexB[i + 2] == 0 && annexB[i + 3] == 1;
                bool sc3 = annexB[i] == 0 && annexB[i + 1] == 0 && annexB[i + 2] == 1;
                if (!sc4 && !sc3)
                {
                    continue;
                }

                int nal = sc4 ? i + 4 : i + 3;
                if (nal < annexB.Length && (annexB[nal] & 0x1f) == 5)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
