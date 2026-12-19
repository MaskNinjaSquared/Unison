#include "pch.h"
#include "AnnexB.h"

namespace Unison {
namespace Uwp {
namespace Media {

namespace {

int StartCodeLen(const uint8_t* data, size_t size, size_t offset) {
  if (offset + 3 < size &&
      data[offset] == 0 && data[offset + 1] == 0 &&
      data[offset + 2] == 0 && data[offset + 3] == 1) {
    return 4;
  }
  if (offset + 2 < size &&
      data[offset] == 0 && data[offset + 1] == 0 && data[offset + 2] == 1) {
    return 3;
  }
  return 0;
}

}  // namespace

bool IsAnnexB(const uint8_t* data, size_t size) {
  return data != nullptr && StartCodeLen(data, size, 0) > 0;
}

std::vector<Nal> AnnexBNals(const uint8_t* data, size_t size) {
  std::vector<Nal> out;
  if (data == nullptr || size == 0) {
    return out;
  }
  size_t start = static_cast<size_t>(-1);
  size_t i = 0;
  while (i < size) {
    int sc = StartCodeLen(data, size, i);
    if (sc > 0) {
      if (start != static_cast<size_t>(-1)) {
        size_t end = i;
        while (end > start && data[end - 1] == 0) {
          --end;
        }
        if (end > start) {
          Nal n;
          n.offset = start;
          n.size = end - start;
          n.type = data[start] & 0x1f;
          out.push_back(n);
        }
      }
      i += static_cast<size_t>(sc);
      start = i;
      continue;
    }
    ++i;
  }
  if (start != static_cast<size_t>(-1) && start < size) {
    Nal n;
    n.offset = start;
    n.size = size - start;
    n.type = data[start] & 0x1f;
    out.push_back(n);
  }
  return out;
}

bool AvccToAnnexB(const uint8_t* data, size_t size, std::vector<uint8_t>& out) {
  out.clear();
  if (data == nullptr) {
    return false;
  }
  size_t i = 0;
  while (i + 4 <= size) {
    uint32_t len = (static_cast<uint32_t>(data[i]) << 24) |
                   (static_cast<uint32_t>(data[i + 1]) << 16) |
                   (static_cast<uint32_t>(data[i + 2]) << 8) |
                   static_cast<uint32_t>(data[i + 3]);
    i += 4;
    if (len == 0 || i + len > size) {
      out.clear();
      return false;
    }
    out.push_back(0);
    out.push_back(0);
    out.push_back(0);
    out.push_back(1);
    out.insert(out.end(), data + i, data + i + len);
    i += len;
  }
  return i == size && !out.empty();
}

bool ToSendableAccessUnit(
    const uint8_t* data,
    size_t size,
    const std::vector<uint8_t>& sequenceHeader,
    std::vector<uint8_t>& out,
    bool* idr) {
  out.clear();
  if (idr != nullptr) {
    *idr = false;
  }
  if (data == nullptr || size == 0) {
    return false;
  }

  std::vector<uint8_t> annex;
  if (IsAnnexB(data, size)) {
    annex.assign(data, data + size);
  } else if (!AvccToAnnexB(data, size, annex)) {
    return false;
  }

  std::vector<Nal> nals = AnnexBNals(annex.data(), annex.size());
  bool hasIdr = false;
  bool hasSps = false;
  for (size_t i = 0; i < nals.size(); ++i) {
    if (nals[i].type == kNalIdr) {
      hasIdr = true;
    }
    if (nals[i].type == kNalSps) {
      hasSps = true;
    }
  }
  if (idr != nullptr) {
    *idr = hasIdr;
  }

  if (hasIdr && !hasSps && !sequenceHeader.empty()) {
    if (IsAnnexB(sequenceHeader.data(), sequenceHeader.size())) {
      out = sequenceHeader;
    } else {
      AvccToAnnexB(sequenceHeader.data(), sequenceHeader.size(), out);
    }
  }
  out.insert(out.end(), annex.begin(), annex.end());
  return !out.empty();
}

}  // namespace Media
}  // namespace Uwp
}  // namespace Unison
