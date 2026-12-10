// =============================================================================
// UwpCallAudioGraphFactory
//
// AudioGraph only accepts 32-bit float EncodingProperties. CreatePcm alone is
// integer PCM and yields FormatNotSupported on CreateAsync (MS docs).
//
// Mobile routing (AudioRoutingManager earpiece/speakerphone) only applies to a
// Communications render stream; a Media graph always plays on the loudspeaker.
// So every Communications variant is tried before falling back to Media.
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using Unison.Voip.Engine.Media;
using Windows.Media.Audio;
using Windows.Media.MediaProperties;
using Windows.Media.Render;

namespace Unison.Uwp.Services.Calls
{
    internal static class UwpCallAudioGraphFactory
    {
        /// <param name="allowDeviceFormat">
        /// Also try Communications at the device's own format (frame nodes resample the
        /// 16 kHz frames). Used by playback so routing is not lost to the Media fallback.
        /// </param>
        /// <param name="log">Receives the chosen category / quantum / rate (health ring).</param>
        public static async Task<AudioGraph> CreateAsync(
            CancellationToken cancellationToken,
            bool allowDeviceFormat = false,
            Action<string> log = null)
        {
            AudioEncodingProperties encoding = CreateFloatMono16k();
            Exception last = null;

            var attempts = new System.Collections.Generic.List<Attempt>
            {
                new Attempt(AudioRenderCategory.Communications, QuantumSizeSelectionMode.LowestLatency, encoding),
                new Attempt(AudioRenderCategory.Communications, QuantumSizeSelectionMode.SystemDefault, encoding)
            };

            if (allowDeviceFormat)
            {
                attempts.Add(new Attempt(AudioRenderCategory.Communications, QuantumSizeSelectionMode.LowestLatency, null));
                attempts.Add(new Attempt(AudioRenderCategory.Communications, QuantumSizeSelectionMode.SystemDefault, null));
            }

            attempts.Add(new Attempt(AudioRenderCategory.Media, QuantumSizeSelectionMode.LowestLatency, encoding));
            attempts.Add(new Attempt(AudioRenderCategory.Media, QuantumSizeSelectionMode.SystemDefault, encoding));

            for (int i = 0; i < attempts.Count; i++)
            {
                Attempt attempt = attempts[i];
                var settings = new AudioGraphSettings(attempt.Category)
                {
                    QuantumSizeSelectionMode = attempt.Quantum
                };
                if (attempt.Encoding != null)
                {
                    settings.EncodingProperties = attempt.Encoding;
                }

                CreateAudioGraphResult result = await AudioGraph.CreateAsync(settings)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);
                if (result.Status == AudioGraphCreationStatus.Success)
                {
                    log?.Invoke(
                        "category=" + attempt.Category +
                        " quantum=" + attempt.Quantum +
                        " format=" + (attempt.Encoding == null ? "device" : "16k") +
                        " rate=" + SafeRate(result.Graph) +
                        " attempt=" + (i + 1) + "/" + attempts.Count);
                    return result.Graph;
                }

                last = new InvalidOperationException(
                    "AudioGraph create failed: " + result.Status +
                    " category=" + attempt.Category +
                    " quantum=" + attempt.Quantum);
                log?.Invoke(
                    "rejected category=" + attempt.Category +
                    " quantum=" + attempt.Quantum +
                    " format=" + (attempt.Encoding == null ? "device" : "16k") +
                    " status=" + result.Status);
            }

            if (last != null)
            {
                throw last;
            }

            throw new InvalidOperationException("AudioGraph create failed.");
        }

        public static AudioEncodingProperties CreateFloatMono16k()
        {
            // AudioGraph requires float32. CreatePcm alone is integer PCM → FormatNotSupported.
            // CreateFloat is fine on modern SDK; Subtype=Float keeps 16299 safe without a
            // compile-time CreateFloat dependency edge case.
            AudioEncodingProperties props = AudioEncodingProperties.CreatePcm(
                (uint)AudioFrameFormat.SampleRate,
                1,
                32);
            props.Subtype = MediaEncodingSubtypes.Float;
            return props;
        }

        private static string SafeRate(AudioGraph graph)
        {
            try
            {
                return graph.EncodingProperties.SampleRate.ToString();
            }
            catch
            {
                return "?";
            }
        }

        private sealed class Attempt
        {
            public Attempt(
                AudioRenderCategory category,
                QuantumSizeSelectionMode quantum,
                AudioEncodingProperties encoding)
            {
                Category = category;
                Quantum = quantum;
                Encoding = encoding;
            }

            public AudioRenderCategory Category { get; }

            public QuantumSizeSelectionMode Quantum { get; }

            public AudioEncodingProperties Encoding { get; }
        }
    }
}
