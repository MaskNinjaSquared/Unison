#pragma once
// C++/CX factory — Unigram OpusCodec pattern: MakeAndInitialize WRL sink, return as IMediaExtension^.
#include "H264CaptureSink.h"

namespace Unison {
namespace Uwp {
namespace Media {

public delegate void H264SampleReadyHandler(
    const Platform::Array<uint8>^ annexB,
    bool keyframe,
    int64 timeHns,
    int64 durationHns);

/// <summary>
/// Creates a Media Foundation H.264 capture sink for StartRecordToCustomSinkAsync.
/// </summary>
public ref class H264CaptureSink sealed {
 public:
  H264CaptureSink();

  event H264SampleReadyHandler^ SampleReady;

  /// <summary>
  /// Builds the hybrid IMediaExtension / IMFMediaSink. Call once before recording.
  /// </summary>
  Windows::Media::IMediaExtension^ CreateMediaExtension();

 private:
  Microsoft::WRL::ComPtr<ABI::Windows::Media::IMediaExtension> _extension;
};

}  // namespace Media
}  // namespace Uwp
}  // namespace Unison
