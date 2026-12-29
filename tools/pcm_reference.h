// SPDX-License-Identifier: GPL-2.0-or-later
// Test-only adapter for the native libresidfp API. Input is a generated test
// script. Output is little-endian binary so every signed PCM bit is compared.
#pragma once
#include "Dac.h"
#include "Limiter.h"
#include <cstring>
#include <stdexcept>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace pcm_test
{
static void bits(uint64_t value, int bytes)
{
    while (bytes-- > 0)
    {
        std::cout.put(static_cast<char>(value & 0xff));
        value >>= 8;
    }
}

static void components()
{
    for (auto model : {reSIDfp::MOS6581, reSIDfp::CSG8580})
        for (int length : {8, 11, 12})
            for (double leak : {0., 0.375, 1.})
            {
                reSIDfp::Dac dac(length);
                dac.kinkedDac(model, leak);
                for (int n = 0; n < (1 << length); n++)
                {
                    double voltage = dac.getOutput(n, length == 12 && model == reSIDfp::MOS6581);
                    uint64_t raw;
                    static_assert(sizeof(voltage) == sizeof(raw));
                    std::memcpy(&raw, &voltage, sizeof(raw));
                    bits(raw, 8);
                }
            }

    for (int n = -81920; n <= 81920; n++)
        bits(static_cast<uint16_t>(reSIDfp::Limiter::softClip(n)), 2);
}

static int run()
{
#ifdef _WIN32
    _setmode(_fileno(stdout), _O_BINARY);
#endif
    std::unique_ptr<reSIDfp::residfp> chip;
    char op;
    int a, b;
    double x, y;
    while (std::cin >> op)
    {
        if (op == 'D') { components(); continue; }
        if (op == 'N')
        {
            // The upstream 6581: restore global model parameters between cases.
            if (chip)
            {
                chip->setFilter6581Range(19. / 39.);
                chip->set6581caps(reSIDfp::CAPS470);
            }
            chip.reset(new reSIDfp::residfp());
            continue;
        }
        if (!chip) return 4;
        switch (op)
        {
        case 'M': std::cin >> a; if (!chip->setChipModel(static_cast<reSIDfp::ChipModel>(a))) return 5; break;
        case 'F': std::cin >> a; chip->setCombinedWaveforms(static_cast<reSIDfp::CombinedWaveforms>(a)); break;
        case 'B': std::cin >> a; chip->enableStrongPS(a != 0); break;
        case 'Z': chip->reset(); break;
        case 'W': std::cin >> a >> b; chip->write(a, b); break;
        case 'I': std::cin >> a; chip->input(a); break;
        case 'L': std::cin >> a; chip->noiseLevel(a); break;
        case 'E': std::cin >> a; chip->enableFilter(a != 0); break;
        case 'K': std::cin >> a; chip->set6581caps(static_cast<reSIDfp::CapsType>(a)); break;
        case 'R': std::cin >> x; chip->setFilter6581Range(x); break;
        case 'C': std::cin >> x; chip->setFilter6581Curve(x); break;
        case 'H': std::cin >> x; chip->setFilter8580Curve(x); break;
        case 'A': std::cin >> x; chip->setDacLeakage(x); break;
        case 'O': std::cin >> x; chip->setOffset6581(x); break;
        case 'X': std::cin >> x; chip->setDCBRes(x); break;
        case 'P':
            std::cin >> x >> a >> y;
            if (!chip->setSamplingParameters(x, static_cast<reSIDfp::SamplingMethod>(a), y)) return 6;
            break;
        case 'T': // exact cycle count
        case 'S': // exact output length
        {
            if (!(std::cin >> a) || a < 1 || a > 1000000) return 7;
            std::vector<short> samples(a);
            const int count = op == 'T' ? chip->clock(static_cast<unsigned>(a), samples.data())
                                        : chip->clock(samples.data(), a);
            const int length = op == 'T' ? count : a;
            if (count < 0 || length > a) return 8;
            bits(count, 4);
            for (int i = 0; i < length; ++i)
                bits(static_cast<uint16_t>(samples[i]), 2);
            for (int offset : {0, 0x1b, 0x1c})
                bits(chip->peek(offset), 1);
            break;
        }
        default: return 2;
        }
        if (!std::cin) return 3;
    }
    return 0;
}
}
