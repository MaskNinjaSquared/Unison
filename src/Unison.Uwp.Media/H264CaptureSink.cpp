#include "pch.h"
#include "H264CaptureSink.h"

using namespace Microsoft::WRL;
using namespace Unison::Uwp::Media;

HRESULT H264StreamSink::RuntimeClassInitialize(IMFMediaSink* parent, IMFMediaType* type, SampleFn fn) {
  _parent = parent;
  _fn = std::move(fn);
  HRESULT hr = MFCreateEventQueue(&_queue);
  if (FAILED(hr)) return hr;
  if (type) {
    _type = type;
    return S_OK;
  }

  // Default H.264 type so GetMediaTypeByIndex / negotiation works before SetCurrentMediaType.
  ComPtr<IMFMediaType> def;
  hr = MFCreateMediaType(&def);
  if (FAILED(hr)) return hr;
  hr = def->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
  if (FAILED(hr)) return hr;
  hr = def->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_H264);
  if (FAILED(hr)) return hr;
  hr = MFSetAttributeSize(def.Get(), MF_MT_FRAME_SIZE, 320, 240);
  if (FAILED(hr)) return hr;
  hr = MFSetAttributeRatio(def.Get(), MF_MT_FRAME_RATE, 30, 1);
  if (FAILED(hr)) return hr;
  _type = def;
  return S_OK;
}

ComPtr<IMFMediaEventQueue> H264StreamSink::Queue() {
  std::lock_guard<std::mutex> lock(_mutex);
  return _queue;
}

IFACEMETHODIMP H264StreamSink::GetEvent(DWORD flags, IMFMediaEvent** event) {
  auto q = Queue();
  return q ? q->GetEvent(flags, event) : MF_E_SHUTDOWN;
}
IFACEMETHODIMP H264StreamSink::BeginGetEvent(IMFAsyncCallback* callback, IUnknown* state) {
  auto q = Queue();
  return q ? q->BeginGetEvent(callback, state) : MF_E_SHUTDOWN;
}
IFACEMETHODIMP H264StreamSink::EndGetEvent(IMFAsyncResult* result, IMFMediaEvent** event) {
  auto q = Queue();
  return q ? q->EndGetEvent(result, event) : MF_E_SHUTDOWN;
}
IFACEMETHODIMP H264StreamSink::QueueEvent(MediaEventType type, REFGUID ext, HRESULT status, const PROPVARIANT* value) {
  auto q = Queue();
  return q ? q->QueueEventParamVar(type, ext, status, value) : MF_E_SHUTDOWN;
}

IFACEMETHODIMP H264StreamSink::GetMediaSink(IMFMediaSink** sink) {
  if (!sink) return E_POINTER;
  *sink = _parent;
  if (_parent) _parent->AddRef();
  return S_OK;
}
IFACEMETHODIMP H264StreamSink::GetIdentifier(DWORD* id) {
  if (!id) return E_POINTER;
  *id = 0;
  return S_OK;
}
IFACEMETHODIMP H264StreamSink::GetMediaTypeHandler(IMFMediaTypeHandler** handler) {
  return QueryInterface(IID_PPV_ARGS(handler));
}

std::vector<uint8_t> H264StreamSink::SequenceHeader() {
  std::vector<uint8_t> header;
  if (!_type) return header;
  UINT32 size = 0;
  if (FAILED(_type->GetBlobSize(MF_MT_MPEG_SEQUENCE_HEADER, &size)) || size == 0) {
    return header;
  }
  header.resize(size);
  if (FAILED(_type->GetBlob(MF_MT_MPEG_SEQUENCE_HEADER, header.data(), size, nullptr))) {
    header.clear();
  }
  return header;
}

IFACEMETHODIMP H264StreamSink::ProcessSample(IMFSample* sample) {
  if (!sample) return E_POINTER;
  ComPtr<IMFMediaBuffer> buffer;
  HRESULT hr = sample->ConvertToContiguousBuffer(&buffer);
  if (FAILED(hr)) return QueueEvent(MEStreamSinkRequestSample, GUID_NULL, S_OK, nullptr);

  BYTE* data = nullptr;
  DWORD size = 0;
  hr = buffer->Lock(&data, nullptr, &size);
  if (SUCCEEDED(hr)) {
    UINT32 clean = 0;
    sample->GetUINT32(MFSampleExtension_CleanPoint, &clean);
    LONGLONG time = -1;
    LONGLONG duration = 0;
    if (FAILED(sample->GetSampleTime(&time))) time = -1;
    sample->GetSampleDuration(&duration);

    std::vector<uint8_t> out;
    bool idr = false;
    if (ToSendableAccessUnit(data, size, SequenceHeader(), out, &idr) && _fn) {
      _fn(out.data(), out.size(), idr || clean != 0, time, duration);
    }
    buffer->Unlock();
  }
  return QueueEvent(MEStreamSinkRequestSample, GUID_NULL, S_OK, nullptr);
}

IFACEMETHODIMP H264StreamSink::PlaceMarker(MFSTREAMSINK_MARKER_TYPE, const PROPVARIANT*, const PROPVARIANT* context) {
  return QueueEvent(MEStreamSinkMarker, GUID_NULL, S_OK, context);
}
IFACEMETHODIMP H264StreamSink::Flush() { return S_OK; }

IFACEMETHODIMP H264StreamSink::IsMediaTypeSupported(IMFMediaType* type, IMFMediaType** closest) {
  if (closest) *closest = nullptr;
  if (!type) return E_POINTER;
  GUID major = GUID_NULL, sub = GUID_NULL;
  type->GetGUID(MF_MT_MAJOR_TYPE, &major);
  type->GetGUID(MF_MT_SUBTYPE, &sub);
  // FCC('AVC1') — MediaCapture may negotiate H264 or AVC1.
  static const GUID kAvc1 = {
      0x31435641, 0x0000, 0x0010, {0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71}};
  if (major == MFMediaType_Video &&
      (sub == MFVideoFormat_H264 || sub == kAvc1)) {
    return S_OK;
  }
  return MF_E_INVALIDMEDIATYPE;
}
IFACEMETHODIMP H264StreamSink::GetMediaTypeCount(DWORD* count) {
  if (!count) return E_POINTER;
  *count = 1;
  return S_OK;
}
IFACEMETHODIMP H264StreamSink::GetMediaTypeByIndex(DWORD index, IMFMediaType** type) {
  if (!type) return E_POINTER;
  if (index != 0 || !_type) return MF_E_NO_MORE_TYPES;
  *type = _type.Get();
  (*type)->AddRef();
  return S_OK;
}
IFACEMETHODIMP H264StreamSink::SetCurrentMediaType(IMFMediaType* type) {
  if (!type) return E_POINTER;
  HRESULT hr = IsMediaTypeSupported(type, nullptr);
  if (FAILED(hr)) return hr;
  _type = type;
  return S_OK;
}
IFACEMETHODIMP H264StreamSink::GetCurrentMediaType(IMFMediaType** type) {
  return GetMediaTypeByIndex(0, type);
}
IFACEMETHODIMP H264StreamSink::GetMajorType(GUID* major) {
  if (!major) return E_POINTER;
  *major = MFMediaType_Video;
  return S_OK;
}

HRESULT H264MediaSink::RuntimeClassInitialize(SampleFn fn) {
  _fn = std::move(fn);
  // FIXED_STREAMS: MediaCapture queries GetStreamSinkCount / GetMajorType before
  // recording — stream must already exist (otherwise 0xC00D36B2 MajorType).
  return MakeAndInitialize<H264StreamSink>(&_stream, this, nullptr, _fn);
}

IFACEMETHODIMP H264MediaSink::SetProperties(ABI::Windows::Foundation::Collections::IPropertySet*) {
  return S_OK;
}

IFACEMETHODIMP H264MediaSink::GetCharacteristics(DWORD* pdwCharacteristics) {
  if (!pdwCharacteristics) return E_POINTER;
  *pdwCharacteristics = MEDIASINK_FIXED_STREAMS | MEDIASINK_CANNOT_MATCH_CLOCK;
  return S_OK;
}

IFACEMETHODIMP H264MediaSink::AddStreamSink(DWORD, IMFMediaType* type, IMFStreamSink** sink) {
  std::lock_guard<std::mutex> lock(_mutex);
  if (_shutdown) return MF_E_SHUTDOWN;
  if (!sink) return E_POINTER;
  if (!_stream) return MF_E_STREAMSINKS_FIXED;
  if (type) {
    HRESULT hr = _stream->SetCurrentMediaType(type);
    if (FAILED(hr)) return hr;
  }
  return _stream.CopyTo(sink);
}

IFACEMETHODIMP H264MediaSink::RemoveStreamSink(DWORD) {
  std::lock_guard<std::mutex> lock(_mutex);
  _stream = nullptr;
  return S_OK;
}

IFACEMETHODIMP H264MediaSink::GetStreamSinkCount(DWORD* count) {
  if (!count) return E_POINTER;
  std::lock_guard<std::mutex> lock(_mutex);
  *count = (!_shutdown && _stream) ? 1u : 0u;
  return S_OK;
}

IFACEMETHODIMP H264MediaSink::GetStreamSinkByIndex(DWORD index, IMFStreamSink** sink) {
  if (!sink) return E_POINTER;
  std::lock_guard<std::mutex> lock(_mutex);
  if (!_stream || index != 0) return MF_E_INVALIDINDEX;
  return _stream.CopyTo(sink);
}

IFACEMETHODIMP H264MediaSink::GetStreamSinkById(DWORD id, IMFStreamSink** sink) {
  if (id != 0) return MF_E_INVALIDSTREAMNUMBER;
  return GetStreamSinkByIndex(0, sink);
}

IFACEMETHODIMP H264MediaSink::SetPresentationClock(IMFPresentationClock* clock) {
  std::lock_guard<std::mutex> lock(_mutex);
  if (_clock) {
    _clock->RemoveClockStateSink(this);
  }
  _clock = clock;
  if (_clock) {
    _clock->AddClockStateSink(this);
  }
  return S_OK;
}

IFACEMETHODIMP H264MediaSink::GetPresentationClock(IMFPresentationClock** clock) {
  if (!clock) return E_POINTER;
  std::lock_guard<std::mutex> lock(_mutex);
  if (!_clock) return MF_E_NO_CLOCK;
  return _clock.CopyTo(clock);
}

IFACEMETHODIMP H264MediaSink::Shutdown() {
  std::lock_guard<std::mutex> lock(_mutex);
  _shutdown = true;
  if (_clock) {
    _clock->RemoveClockStateSink(this);
    _clock = nullptr;
  }
  _stream = nullptr;
  return S_OK;
}

IFACEMETHODIMP H264MediaSink::OnClockStart(MFTIME, LONGLONG) {
  if (_stream) {
    PROPVARIANT var;
    PropVariantInit(&var);
    _stream->QueueEvent(MEStreamSinkStarted, GUID_NULL, S_OK, &var);
    _stream->QueueEvent(MEStreamSinkRequestSample, GUID_NULL, S_OK, &var);
  }
  return S_OK;
}
IFACEMETHODIMP H264MediaSink::OnClockStop(MFTIME) {
  if (_stream) {
    _stream->QueueEvent(MEStreamSinkStopped, GUID_NULL, S_OK, nullptr);
  }
  return S_OK;
}
IFACEMETHODIMP H264MediaSink::OnClockPause(MFTIME) { return S_OK; }
IFACEMETHODIMP H264MediaSink::OnClockRestart(MFTIME) { return S_OK; }
IFACEMETHODIMP H264MediaSink::OnClockSetRate(MFTIME, float) { return S_OK; }

HRESULT Unison::Uwp::Media::CreateH264CaptureSink(SampleFn fn, ABI::Windows::Media::IMediaExtension** extension) {
  if (!extension) return E_POINTER;
  ComPtr<H264MediaSink> sink;
  HRESULT hr = MakeAndInitialize<H264MediaSink>(&sink, std::move(fn));
  if (FAILED(hr)) return hr;
  return sink.CopyTo(extension);
}
