#pragma once
// H.264 Annex-B helpers (Sup Data/annexb — plain C++11).
#include <stddef.h>
#include <stdint.h>
#include <vector>

namespace Unison {
namespace Uwp {
namespace Media {

enum NalType {
  kNalSlice = 1,
  kNalIdr = 5,
  kNalSps = 7,
  kNalPps = 8
};

struct Nal {
  size_t offset;
  size_t size;
  int type;
};

std::vector<Nal> AnnexBNals(const uint8_t* data, size_t size);
bool IsAnnexB(const uint8_t* data, size_t size);
bool AvccToAnnexB(const uint8_t* data, size_t size, std::vector<uint8_t>& out);
bool ToSendableAccessUnit(
    const uint8_t* data,
    size_t size,
    const std::vector<uint8_t>& sequenceHeader,
    std::vector<uint8_t>& out,
    bool* idr);

}  // namespace Media
}  // namespace Uwp
}  // namespace Unison
