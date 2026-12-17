#pragma once
// Custom IMFMediaSink for MediaCapture.StartRecordToCustomSinkAsync.
// Ports: Sup CallVideo.cpp StreamSink + MediaSink (WRL ClassicComMix).
#include "pch.h"
#include "AnnexB.h"

namespace Unison {
namespace Uwp {
namespace Media {

using SampleFn = std::function<void(
    const uint8_t* data,
    size_t size,
    bool keyframe,
    LONGLONG timeHns,
    LONGLONG durationHns)>;

class H264StreamSink;

class H264MediaSink
    : public Microsoft::WRL::RuntimeClass<
          Microsoft::WRL::RuntimeClassFlags<Microsoft::WRL::WinRtClassicComMix>,
          ABI::Windows::Media::IMediaExtension,
          IMFMediaSink,
          IMFClockStateSink,
          Microsoft::WRL::FtmBase> {
  InspectableClass(L"Unison.Uwp.Media.H264MediaSink", BaseTrust)

 public:
  HRESULT RuntimeClassInitialize(SampleFn fn);

  // IMediaExtension
  IFACEMETHODIMP SetProperties(ABI::Windows::Foundation::Collections::IPropertySet* configuration) override;

  // IMFMediaSink
  IFACEMETHODIMP GetCharacteristics(DWORD* pdwCharacteristics) override;
  IFACEMETHODIMP AddStreamSink(DWORD id, IMFMediaType* type, IMFStreamSink** sink) override;
  IFACEMETHODIMP RemoveStreamSink(DWORD id) override;
  IFACEMETHODIMP GetStreamSinkCount(DWORD* count) override;
  IFACEMETHODIMP GetStreamSinkByIndex(DWORD index, IMFStreamSink** sink) override;
  IFACEMETHODIMP GetStreamSinkById(DWORD id, IMFStreamSink** sink) override;
  IFACEMETHODIMP SetPresentationClock(IMFPresentationClock* clock) override;
  IFACEMETHODIMP GetPresentationClock(IMFPresentationClock** clock) override;
  IFACEMETHODIMP Shutdown() override;

  // IMFClockStateSink
  IFACEMETHODIMP OnClockStart(MFTIME, LONGLONG) override;
  IFACEMETHODIMP OnClockStop(MFTIME) override;
  IFACEMETHODIMP OnClockPause(MFTIME) override;
  IFACEMETHODIMP OnClockRestart(MFTIME) override;
  IFACEMETHODIMP OnClockSetRate(MFTIME, float) override;

 private:
  friend class H264StreamSink;
  std::mutex _mutex;
  SampleFn _fn;
  Microsoft::WRL::ComPtr<H264StreamSink> _stream;
  Microsoft::WRL::ComPtr<IMFPresentationClock> _clock;
  bool _shutdown = false;
};

class H264StreamSink
    : public Microsoft::WRL::RuntimeClass<
          Microsoft::WRL::RuntimeClassFlags<Microsoft::WRL::ClassicCom>,
          Microsoft::WRL::ChainInterfaces<IMFStreamSink, IMFMediaEventGenerator>,
          IMFMediaTypeHandler,
          Microsoft::WRL::FtmBase> {
 public:
  HRESULT RuntimeClassInitialize(IMFMediaSink* parent, IMFMediaType* type, SampleFn fn);

  IFACEMETHODIMP GetEvent(DWORD flags, IMFMediaEvent** event) override;
  IFACEMETHODIMP BeginGetEvent(IMFAsyncCallback* callback, IUnknown* state) override;
  IFACEMETHODIMP EndGetEvent(IMFAsyncResult* result, IMFMediaEvent** event) override;
  IFACEMETHODIMP QueueEvent(MediaEventType type, REFGUID ext, HRESULT status, const PROPVARIANT* value) override;

  IFACEMETHODIMP GetMediaSink(IMFMediaSink** sink) override;
  IFACEMETHODIMP GetIdentifier(DWORD* id) override;
  IFACEMETHODIMP GetMediaTypeHandler(IMFMediaTypeHandler** handler) override;
  IFACEMETHODIMP ProcessSample(IMFSample* sample) override;
  IFACEMETHODIMP PlaceMarker(MFSTREAMSINK_MARKER_TYPE type, const PROPVARIANT* markerValue, const PROPVARIANT* contextValue) override;
  IFACEMETHODIMP Flush() override;

  IFACEMETHODIMP IsMediaTypeSupported(IMFMediaType* type, IMFMediaType** closest) override;
  IFACEMETHODIMP GetMediaTypeCount(DWORD* count) override;
  IFACEMETHODIMP GetMediaTypeByIndex(DWORD index, IMFMediaType** type) override;
  IFACEMETHODIMP SetCurrentMediaType(IMFMediaType* type) override;
  IFACEMETHODIMP GetCurrentMediaType(IMFMediaType** type) override;
  IFACEMETHODIMP GetMajorType(GUID* major) override;

 private:
  Microsoft::WRL::ComPtr<IMFMediaEventQueue> Queue();
  std::vector<uint8_t> SequenceHeader();

  IMFMediaSink* _parent = nullptr;
  Microsoft::WRL::ComPtr<IMFMediaType> _type;
  Microsoft::WRL::ComPtr<IMFMediaEventQueue> _queue;
  SampleFn _fn;
  std::mutex _mutex;
};

HRESULT CreateH264CaptureSink(SampleFn fn, ABI::Windows::Media::IMediaExtension** extension);

}  // namespace Media
}  // namespace Uwp
}  // namespace Unison
