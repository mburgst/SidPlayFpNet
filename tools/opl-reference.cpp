// SPDX-License-Identifier: GPL-2.0-or-later
// Native oracle for tests/Checks/OplChecks.cs. Build against the pinned libsidplayfp 3.3.0:
// g++ -std=c++17 -O2 -I"$SRC" tools/opl-reference.cpp "$SRC/.libs/libsidplayfp.a" -o opl-reference
// The managed tests send the same commands they run locally over standard input.
#include "libs/emu8950/emu8950.h"
#include <array>
#include <cstdint>
#include <cstdio>
#include <iostream>
#include <memory>
#include <vector>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

// Each record is four little-endian bytes of PCM or mask, then data and status.
static void emit(OPL* chip, uint32_t value)
{
    uint8_t bytes[] = { uint8_t(value), uint8_t(value >> 8), uint8_t(value >> 16),
                        uint8_t(value >> 24), OPL_readIO(chip), OPL_status(chip) };
    std::fwrite(bytes, 1, sizeof bytes, stdout);
}

int main()
{
#ifdef _WIN32
    if (_setmode(_fileno(stdout), _O_BINARY) == -1) return 1;
#endif
    std::cin.tie(nullptr);
    std::unique_ptr<OPL, decltype(&OPL_delete)> owner(nullptr, OPL_delete);
    std::unique_ptr<OPL_RateConv, decltype(&OPL_RateConv_delete)> conv(nullptr, OPL_RateConv_delete);
    std::vector<uint8_t> saved;
    int savedRate = 0, savedType = -1;
    char op;
    int a, b, c;
    while (std::cin >> op >> a >> b >> c)
    {
        if (op == 'N')
        {
            if (a < 0 || a > 2 || b < 8000 || b > 192000) return 2;
            owner.reset(OPL_new(3579545, b));
            if (!owner) return 3;
            OPL_setChipType(owner.get(), a);
        }
        OPL* chip = owner.get();
        if (!chip) return 4;
        uint32_t value = 0;
        switch (op)
        {
            case 'N': break;
            case 'Q': OPL_setQuality(chip, a); break;
            case 'V':
                if (a <= 0 || b <= 0 || c <= 0 || c > 8) return 10;
                conv.reset(OPL_RateConv_new(a / 72.0, b, c));
                OPL_RateConv_reset(conv.get());
                break;
            case 'Z': if (!conv) return 11; OPL_RateConv_reset(conv.get()); break;
            case 'G':
            case 'J':
                if (!conv || a < 0 || a >= conv->ch) return 12;
                if (op == 'G') value = uint16_t(OPL_RateConv_getData(conv.get(), a));
                else OPL_RateConv_putData(conv.get(), a, int16_t(b));
                break;
            case 'C': OPL_setChipType(chip, a); break;
            case 'W': OPL_writeReg(chip, a, b); break;
            case 'I': OPL_writeIO(chip, a, b); break;
            case 'R': OPL_reset(chip); break;
            case 'S':
                if (a < 8000 || a > 192000) return 5;
                OPL_setRate(chip, a);
                break;
            case 'M': value = OPL_setMask(chip, uint32_t(a)); break;
            case 'P': OPL_setPan(chip, a, b); break;
            case 'F':
            {
                float gains[] = {b / 8192.f, c / 8192.f};
                OPL_setPanFine(chip, a, gains);
                break;
            }
            case 'D':
            {
                std::array<uint8_t, 2048> data;
                for (uint32_t i = 0; i < data.size(); i++)
                    data[i] = uint8_t((i * 197 + c) ^ (i >> 2) ^ (i * i >> 4));
                OPL_writeADPCMData(chip, a, b, data.size(), data.data());
                break;
            }
            case 'X':
                savedRate = chip->rate;
                savedType = chip->chip_type;
                saved.resize(OPL_save_state(chip, nullptr));
                OPL_save_state(chip, saved.data());
                break;
            case 'L':
                if (saved.empty() || savedType != chip->chip_type || savedRate != int(chip->rate)) return 6;
                OPL_load_state(chip, saved.data(), int(saved.size()));
                break;
            case 'A':
            case 'B':
                if (a < 1 || a > 65536) return 7;
                for (int i = 0; i < a; i++)
                {
                    if (op == 'A')
                        emit(chip, uint16_t(OPL_calc(chip)));
                    else
                    {
                        int32_t pair[2];
                        OPL_calcStereo(chip, pair);
                        emit(chip, uint16_t(pair[0]) | (uint32_t(uint16_t(pair[1])) << 16));
                    }
                }
                continue;
            default: return 8;
        }
        emit(chip, value);
    }
    return std::cin.eof() && !std::ferror(stdout) ? 0 : 9;
}
