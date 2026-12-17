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

namespace Unison.Uwp.Services.Calls
{
    public sealed class UwpCallVideoRenderer : IDisposable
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
        private bool _disposed;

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

        public void Detach()
        {
            lock (_gate)
            {
                if (_element != null)
                {
                    _element.Source = null;
                }

                _element = null;
                TeardownSourceLocked();
            }
        }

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

            lock (_gate)
            {
                if (!_opened)
                {
                    OpenLocked(width, height);
                }

                if (_queue.Count >= MaxQueuedFrames)
                {
                    _queue.Clear();
                }

                _queue.Enqueue(new VideoFrame
                {
                    AnnexB = annexB,
                    Timestamp = TimeSpan.FromTicks(Environment.TickCount * 10000L),
                    Duration = duration.Ticks > 0 ? duration : TimeSpan.FromMilliseconds(66)
                });
                TryFulfillLocked();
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
