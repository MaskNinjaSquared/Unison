// =============================================================================
// UwpCallVideoCapture
//
// MediaCapture → H264CaptureSink (C++ IMFMediaSink) → Annex-B callback.
// Ports: Sup CallVideo camera path. Requires Unison.Uwp.Media.
// =============================================================================
using System;
using System.Threading.Tasks;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.UI.Xaml.Controls;

namespace Unison.Uwp.Services.Calls
{
    public sealed class UwpCallVideoCapture : IDisposable
    {
        private MediaCapture _capture;
        private global::Unison.Uwp.Media.H264CaptureSink _sink;
        private CaptureElement _preview;
        private bool _recording;
        private bool _disposed;

        public event Action<byte[], bool, long, long> SampleReady;

        public bool IsRunning => _recording;

        public async Task StartAsync(bool frontCamera, CaptureElement preview)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(UwpCallVideoCapture));
            }

            await StopAsync().ConfigureAwait(true);

            _preview = preview;
            _capture = new MediaCapture();
            var settings = new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu
            };

            var devices = await Windows.Devices.Enumeration.DeviceInformation
                .FindAllAsync(Windows.Devices.Enumeration.DeviceClass.VideoCapture)
                .AsTask()
                .ConfigureAwait(true);
            foreach (var device in devices)
            {
                string panel = null;
                if (device.EnclosureLocation != null)
                {
                    panel = device.EnclosureLocation.Panel.ToString();
                }

                bool isFront = string.Equals(panel, "Front", StringComparison.OrdinalIgnoreCase);
                if (frontCamera == isFront || devices.Count == 1)
                {
                    settings.VideoDeviceId = device.Id;
                    break;
                }
            }

            await _capture.InitializeAsync(settings).AsTask().ConfigureAwait(true);

            await TrySetPreferredFormatAsync(_capture, MediaStreamType.VideoRecord)
                .ConfigureAwait(true);
            await TrySetPreferredFormatAsync(_capture, MediaStreamType.VideoPreview)
                .ConfigureAwait(true);

            // Record before preview: starting preview first left some desktop cams in a
            // state where StartRecordToCustomSinkAsync returned MF_E_INVALIDREQUEST.
            MediaEncodingProfile profile = BuildH264OnlyProfile();
            _sink = new global::Unison.Uwp.Media.H264CaptureSink();
            _sink.SampleReady += OnNativeSampleReady;
            Windows.Media.IMediaExtension extension = _sink.CreateMediaExtension();
            await _capture
                .StartRecordToCustomSinkAsync(profile, extension)
                .AsTask()
                .ConfigureAwait(true);
            _recording = true;

            if (_preview != null)
            {
                _preview.Source = _capture;
                _preview.FlowDirection = frontCamera
                    ? Windows.UI.Xaml.FlowDirection.RightToLeft
                    : Windows.UI.Xaml.FlowDirection.LeftToRight;
                try
                {
                    await _capture.StartPreviewAsync().AsTask().ConfigureAwait(true);
                }
                catch
                {
                    // Encode can succeed without a local preview surface.
                }
            }
        }

        /// <summary>
        /// Clean video-only profile. Do not copy CreateMp4 (container + ConstrainedBaseline
        /// + keyframe props) — that combination returns MF_E_INVALIDMEDIATYPE on custom sinks.
        /// </summary>
        private static MediaEncodingProfile BuildH264OnlyProfile()
        {
            VideoEncodingProperties video = VideoEncodingProperties.CreateH264();
            video.Width = 320;
            video.Height = 240;
            video.FrameRate.Numerator = 15;
            video.FrameRate.Denominator = 1;
            video.Bitrate = 400000;
            try
            {
                video.ProfileId = H264ProfileIds.Baseline;
            }
            catch
            {
                // ProfileId may be unsupported on older contracts.
            }

            return new MediaEncodingProfile
            {
                Video = video
            };
        }

        private static async Task TrySetPreferredFormatAsync(
            MediaCapture capture,
            MediaStreamType streamType)
        {
            try
            {
                var props = capture.VideoDeviceController
                    .GetAvailableMediaStreamProperties(streamType);
                VideoEncodingProperties best = null;
                foreach (IMediaEncodingProperties p in props)
                {
                    var v = p as VideoEncodingProperties;
                    if (v == null || v.Width == 0 || v.Height == 0)
                    {
                        continue;
                    }

                    if ((v.Width % 2) != 0 || (v.Height % 2) != 0)
                    {
                        continue;
                    }

                    if (v.Width > 640 || v.Height > 480)
                    {
                        continue;
                    }

                    if (best == null ||
                        (v.Width * v.Height) < (best.Width * best.Height))
                    {
                        best = v;
                    }
                }

                if (best != null)
                {
                    await capture.VideoDeviceController
                        .SetMediaStreamPropertiesAsync(streamType, best)
                        .AsTask()
                        .ConfigureAwait(true);
                }
            }
            catch
            {
                // Device may not expose the stream type; encoder still picks a default.
            }
        }

        public async Task StopAsync()
        {
            if (_capture == null)
            {
                return;
            }

            try
            {
                if (_recording)
                {
                    await _capture.StopRecordAsync().AsTask().ConfigureAwait(true);
                }
            }
            catch
            {
                // Encoder stop can return E_INVALIDARG after a failed open (Sup).
            }

            try
            {
                if (_preview != null && _preview.Source != null)
                {
                    await _capture.StopPreviewAsync().AsTask().ConfigureAwait(true);
                }
            }
            catch
            {
            }

            if (_preview != null)
            {
                _preview.Source = null;
            }

            if (_sink != null)
            {
                _sink.SampleReady -= OnNativeSampleReady;
                _sink = null;
            }

            _capture.Dispose();
            _capture = null;
            _recording = false;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                StopAsync().GetAwaiter().GetResult();
            }
            catch
            {
            }
        }

        private void OnNativeSampleReady(
            byte[] annexB,
            bool keyframe,
            long timeHns,
            long durationHns)
        {
            SampleReady?.Invoke(annexB, keyframe, timeHns, durationHns);
        }
    }
}
