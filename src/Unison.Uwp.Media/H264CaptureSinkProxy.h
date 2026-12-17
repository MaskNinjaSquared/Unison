#pragma once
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
/// WinRT façade for MediaCapture.StartRecordToCustomSinkAsync.
/// Implements IMediaExtension; QI also yields IMFMediaSink (WRL hybrid).
/// </summary>
public ref class H264CaptureSink sealed : public Windows::Media::IMediaExtension {
 public:
  H264CaptureSink();
  virtual ~H264CaptureSink();

  virtual void SetProperties(Windows::Foundation::Collections::IPropertySet^ configuration);

  event H264SampleReadyHandler^ SampleReady;

  /// <summary>Returns this as IMediaExtension for StartRecordToCustomSinkAsync.</summary>
  Windows::Media::IMediaExtension^ AsMediaExtension();

 private:
  Microsoft::WRL::ComPtr<ABI::Windows::Media::IMediaExtension> _extension;
  void EnsureSink();
};

}  // namespace Media
}  // namespace Uwp
}  // namespace Unison
