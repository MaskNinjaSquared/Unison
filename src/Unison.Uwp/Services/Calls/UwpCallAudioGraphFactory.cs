// =============================================================================
// UwpCallAudioGraphFactory
//
// AudioGraph only accepts 32-bit float EncodingProperties. CreatePcm alone is
// integer PCM and yields FormatNotSupported on CreateAsync (MS docs).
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
        public static async Task<AudioGraph> CreateAsync(
            CancellationToken cancellationToken)
        {
            AudioEncodingProperties encoding = CreateFloatMono16k();
            Exception last = null;

            // Prefer Communications (VoIP routing); fall back to Media when the
            // endpoint rejects the format / quantum combo.
            AudioRenderCategory[] categories =
            {
                AudioRenderCategory.Communications,
                AudioRenderCategory.Media
            };
            QuantumSizeSelectionMode[] quantums =
            {
                QuantumSizeSelectionMode.LowestLatency,
                QuantumSizeSelectionMode.SystemDefault
            };

            for (int c = 0; c < categories.Length; c++)
            {
                for (int q = 0; q < quantums.Length; q++)
                {
                    var settings = new AudioGraphSettings(categories[c])
                    {
                        EncodingProperties = encoding,
                        QuantumSizeSelectionMode = quantums[q]
                    };

                    CreateAudioGraphResult result = await AudioGraph.CreateAsync(settings)
                        .AsTask(cancellationToken)
                        .ConfigureAwait(false);
                    if (result.Status == AudioGraphCreationStatus.Success)
                    {
                        return result.Graph;
                    }

                    last = new InvalidOperationException(
                        "AudioGraph create failed: " + result.Status +
                        " category=" + categories[c] +
                        " quantum=" + quantums[q]);
                }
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
    }
}
