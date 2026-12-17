#include "pch.h"
#include "H264CaptureSinkProxy.h"

using namespace Unison::Uwp::Media;
using namespace Platform;
using namespace Windows::Foundation::Collections;
using namespace Windows::Media;
using namespace Microsoft::WRL;

H264CaptureSink::H264CaptureSink() {}

H264CaptureSink::~H264CaptureSink() {
  _extension = nullptr;
}

void H264CaptureSink::EnsureSink() {
  if (_extension) {
    return;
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

  ABI::Windows::Media::IMediaExtension* raw = nullptr;
  HRESULT hr = CreateH264CaptureSink(std::move(fn), &raw);
  if (FAILED(hr) || raw == nullptr) {
    throw ref new FailureException(L"H264CaptureSink could not create the Media Foundation sink.");
  }
  _extension.Attach(raw);
}

void H264CaptureSink::SetProperties(IPropertySet^ configuration) {
  EnsureSink();
  if (_extension && configuration != nullptr) {
    ComPtr<ABI::Windows::Foundation::Collections::IPropertySet> abi;
    reinterpret_cast<IUnknown*>(configuration)->QueryInterface(IID_PPV_ARGS(&abi));
    if (abi) {
      _extension->SetProperties(abi.Get());
    }
  }
}

IMediaExtension^ H264CaptureSink::AsMediaExtension() {
  EnsureSink();
  ComPtr<IInspectable> inspectable;
  _extension.As(&inspectable);
  // MediaCapture QIs this object for IMFMediaSink — must be the WRL hybrid, not this CX wrapper.
  return safe_cast<IMediaExtension^>(reinterpret_cast<Object^>(inspectable.Get()));
}
