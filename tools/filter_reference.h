// SPDX-License-Identifier: GPL-2.0-or-later
// Test-only stream of unsigned 16-bit little-endian filter table entries.
#pragma once

#include "FilterModelConfig6581.h"
#include "FilterModelConfig8580.h"
#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <iostream>
#include <memory>
#include <vector>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace filter_test {

inline void write(const uint16_t* values, int count)
{
    unsigned char bytes[16384];
    while (count > 0)
    {
        int n = std::min(count, 8192);
        for (int i = 0; i < n; ++i)
        {
            bytes[2*i] = static_cast<unsigned char>(values[i]);
            bytes[2*i+1] = static_cast<unsigned char>(values[i] >> 8);
        }
        std::cout.write(reinterpret_cast<const char*>(bytes), 2*n);
        values += n;
        count -= n;
    }
}

inline void dump(const reSIDfp::FilterModelConfig& model)
{
    using Config = reSIDfp::FilterModelConfig;
    write(model.getMixer(), Config::mixer_offset<8>::value);
    write(model.getSummer(), Config::summer_offset<5>::value);
    write(model.getResonance(), 16 << 16);
    write(model.getVolume(), 16 << 16);
    std::vector<uint16_t> reverse(1 << 16);
    for (int i = 0; i < (1 << 16); ++i)
        reverse[i] = model.getOpampRev(i);
    write(reverse.data(), 1 << 16);
}

inline int run()
{
#ifdef _WIN32
    if (_setmode(_fileno(stdout), _O_BINARY) == -1) return 1;
#endif
    auto* mos = reSIDfp::FilterModelConfig6581::getInstance();
    dump(*mos);
    dump(*reSIDfp::FilterModelConfig8580::getInstance());
    std::unique_ptr<uint16_t[]> cutoff(mos->getDAC(0.5));
    write(cutoff.get(), 1 << 11);
    std::cout.flush();
    return std::cout ? 0 : 1;
}

} // namespace filter_test
