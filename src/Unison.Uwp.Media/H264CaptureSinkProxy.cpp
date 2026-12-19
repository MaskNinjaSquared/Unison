#include "pch.h"
#include "H264CaptureSinkProxy.h"

using namespace Unison::Uwp::Media;
using namespace Platform;
using namespace Windows::Media;
using namespace Microsoft::WRL;

H264CaptureSink::H264CaptureSink() {}

IMediaExtension^ H264CaptureSink::CreateMediaExtension() {
  if (_extension) {
    return reinterpret_cast<IMediaExtension^>(_extension.Get());
  }

  WeakReference weak(this);
  SampleFn fn = [weak](const uint8_t* data, size_t size, bool keyframe, LONGLONG timeHns, LONGLONG durationHns) {
    H264CaptureSink^ self = weak.Resolve<H264CaptureSink>();
    if (self == nullptr || data == nullptr || size == 0) {
      return;
    }
    auto bytes = ref new Array<uint8>(static_cast<unsigned int>(size));
    memcpy(bytes->Data, data, size);
    self->SampleReady(bytes, keyframe, timeHns, durationHns);
  };

  ComPtr<ABI::Windows::Media::IMediaExtension> sink;
  HRESULT hr = CreateH264CaptureSink(std::move(fn), &sink);
  if (FAILED(hr) || !sink) {
    throw Exception::CreateException(hr, L"H264CaptureSink could not create the Media Foundation sink.");
  }

  _extension = sink;
  return reinterpret_cast<IMediaExtension^>(_extension.Get());
}
