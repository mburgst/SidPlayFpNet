// SPDX-License-Identifier: GPL-2.0-or-later
// Standalone test oracle. Link the pinned libsidplayfp 3.3.0 SIDLite archive.
// Receives synthetic register traffic from SidLiteChecks.cs over standard input.
#include "SID.h"
#include <array>
#include <cstdint>
#include <cstdio>
#include <iostream>
#include <vector>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

int main()
{
#ifdef _WIN32
    if (_setmode(_fileno(stdout), _O_BINARY) == -1) return 1;
#endif
    std::ios::sync_with_stdio(false);
    std::cin.tie(nullptr);

    // WavGen::reset intentionally leaves the oscillator and envelope latches
    // and two modulation signals alone. Static storage gives them a defined
    // initial value while preserving this behaviour on every subsequent reset.
    static SIDLite::SID sid;
    std::array<short, 16384> samples;
    std::vector<uint8_t> bytes;
    auto word = [&](uint32_t value, int width) {
        for (int i = 0; i < width; ++i)
            bytes.push_back(static_cast<uint8_t>(value >> (8 * i)));
    };

    bool configured = false;
    char command;
    int a, b;
    while (std::cin >> command)
    {
        switch (command)
        {
        case 'P':
            if (!(std::cin >> a >> b) || a < 900000 || a > 1100000 || b < 0 || b > 65535) return 2;
            if (sid.setSamplingParameters(a, b))
            {
                configured = true;
                std::cout.put(1);
            }
            else std::cout.put(0);
            break;
        case 'M':
            if (!(std::cin >> a) || a < 0 || a > 1) return 2;
            sid.setChipModel(a ? SIDLite::SID::model_t::MOS8580 : SIDLite::SID::model_t::MOS6581);
            break;
        case 'D':
            if (!(std::cin >> a)) return 2;
            sid.setRealSIDmode(a != 0);
            break;
        case 'Z':
            sid.reset();
            break;
        case 'W':
            if (!(std::cin >> a >> b) || a < 0 || a >= 32 || b < 0 || b > 255) return 2;
            sid.write(a, b);
            break;
        case 'C':
        {
            // At 900 kHz and 48 kHz the largest permitted block plus any
            // fractional carry uses fewer than 15,000 sample slots.
            if (!(std::cin >> a) || a < 0 || a > 262144 || !configured) return 2;
            const int count = sid.clock(a, samples.data());
            bytes.clear();
            word(count, 4);
            for (int i = 0; i < count; ++i) word(samples[i], 2);
            word(sid.getLevel(), 4);
            for (int addr = 0; addr < 32; ++addr) word(sid.read(addr), 1);
            std::cout.write(reinterpret_cast<const char*>(bytes.data()), bytes.size());
            break;
        }
        default: return 2;
        }
    }
    std::cout.flush();
    return std::cout ? 0 : 1;
}
