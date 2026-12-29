// SPDX-License-Identifier: GPL-2.0-or-later
// Independent test instrument driving the libsidplayfp 3.3.0 public API.
#include <sidplayfp/sidplayfp.h>
#include <sidplayfp/SidConfig.h>
#include <sidplayfp/SidTune.h>
#include <sidplayfp/SidInfo.h>
#include "builders/residfp-builder/residfp.h"
#include "builders/sidlite-builder/sidlite.h"
#include <iostream>
#include <cstdio>
#include <cstdint>
#include <string>
#include <vector>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

static void number(uint32_t value)
{
    for (int i = 0; i < 32; i += 8) std::cout.put(static_cast<char>(value >> i));
}
static void field(const std::string& value)
{
    number(value.size());
    std::cout.write(value.data(), value.size());
}
static void pcm(const short* data, int length)
{
    for (int i = 0; i < length; ++i)
    {
        std::cout.put(static_cast<char>(data[i]));
        std::cout.put(static_cast<char>(data[i] >> 8));
    }
}

int main()
{
#ifdef _WIN32
    _setmode(_fileno(stdout), _O_BINARY);
    _setmode(_fileno(stderr), _O_BINARY);
#endif
    std::string hex;
    if (!(std::cin >> hex)) return 1;
    std::vector<uint8_t> bytes;
    for (size_t i = 0; i < hex.size(); i += 2)
        bytes.push_back(static_cast<uint8_t>(std::stoul(hex.substr(i, 2), nullptr, 16)));
    SidTune tune(bytes.data(), bytes.size());
    if (!tune.getStatus()) return 2;
    ReSIDfpBuilder fp("fp");
    SIDLiteBuilder lite("lite");
    sidplayfp engine;
    bool stereo = false, loaded = false;
    field(fp.credits()); field(lite.credits());
    field(fp.name()); field(lite.name()); field(fp.error()); field(lite.error());
    char command;
    int a, b, c;
    std::vector<short> mix(16384);
    while (std::cin >> command >> a >> b >> c)
    {
        int result = 1;
        switch (command)
        {
        case 'C':
        {
            SidConfig cfg = engine.config();
            cfg.sidEmulation = a == 0 ? static_cast<sidbuilder*>(&fp) :
                a == 1 ? static_cast<sidbuilder*>(&lite) : nullptr;
            cfg.frequency = b;
            cfg.powerOnDelay = 73;
            cfg.secondSidAddress = (c & 1) ? 0xd420 : 0;
            cfg.thirdSidAddress = (c & 2) ? 0xd440 : 0;
            cfg.defaultC64Model = c & 4 ? SidConfig::NTSC : SidConfig::PAL;
            cfg.forceC64Model = (c & 4) != 0;
            cfg.forceSidModel = (c & 8) != 0;
            cfg.digiBoost = (c & 8) != 0;
            cfg.forceOpl = (c & 16) != 0;
            cfg.oplModel = c & 32 ? SidConfig::YM3526 : SidConfig::YM3812;
            if (c & 64) cfg.secondSidAddress = 0xd800;
            number(engine.config().compare(cfg));
            result = engine.config(cfg);
            if (loaded && result && engine.installedSIDs()) engine.initMixer(stereo);
            break;
        }
        case 'L':
            tune.selectSong(a);
            result = engine.load(&tune);
            loaded = result;
            if (loaded && engine.installedSIDs()) engine.initMixer(stereo);
            break;
        case 'U': result = engine.load(nullptr); loaded = false; break;
        case 'D': engine.debug(a, stderr); break;
        case 'R': result = engine.reset(); break;
        case 'Z': engine.zeroXyHack(a); break;
        case 'I': stereo = a; engine.initMixer(stereo); break;
        case 'M': engine.mute(a, b, c); break;
        case 'F': engine.filter(a, b); break;
        case 'A':
            switch (a)
            {
            case 0: fp.filter6581Curve(b / 100.); break;
            case 1: fp.filter8580Curve(b / 100.); break;
            case 2: fp.filter6581Range(b / 100.); break;
            case 3: fp.dacLeakage(b / 100.); break;
            case 4: fp.offset6581(b / 100.); break;
            case 5: fp.dcbRes(b / 100.); break;
            case 6: fp.combinedWaveformsStrength(static_cast<SidConfig::sid_cw_t>(b)); break;
            case 7: fp.set6581caps(static_cast<SidConfig::sid_caps_t>(b)); break;
            case 8: fp.setNoiseLevel(b); break;
            case 9: fp.enableStrongPS(b); break;
            default: return 5;
            }
            break;
        case 'P':
        {
            result = engine.play(a);
            if (result < 0 || !engine.installedSIDs()) break;
            number(engine.getBufSize(a));
            number(engine.getBufSize(65535));
            number(engine.getCia1TimerA());
            std::vector<short*> chips(engine.installedSIDs());
            engine.buffers(chips.data());
            for (size_t i = 0; i < chips.size(); ++i)
            {
                uint8_t regs[32] = {};
                if (!engine.getSidStatus(i, regs)) return 3;
                std::cout.write(reinterpret_cast<const char*>(regs), 32);
                pcm(chips[i], result);
            }
            if (engine.installedOpl()) pcm(engine.oplBuffer(), result);
            const auto count = engine.mix(mix.data(), result);
            number(count); pcm(mix.data(), count);
            break;
        }
        case 'B':
        {
            if (!engine.installedOpl() || c < 0 || c > 127) return 6;
            std::vector<short*> chips(engine.installedSIDs());
            engine.buffers(chips.data());
            short* fm = engine.oplBuffer();
            pcm(fm, c);
            for (int k = 0; k < c; ++k)
            {
                for (size_t chip = 0; chip < chips.size(); ++chip)
                    chips[chip][k] = short(chip * 17 + k * 1222);
                fm[k] = short(k * 765 - 32100);
            }
            break;
        }
        case 'X':
        {
            const auto count = engine.mix(mix.data(), a);
            number(count); pcm(mix.data(), count);
            break;
        }
        default: return 4;
        }
        number(result); number(fp.usedDevices()); number(lite.usedDevices());
        number(engine.installedSIDs()); number(engine.installedOpl());
        number(engine.timeMs()); number(engine.time());
        field(engine.error());
        if (loaded)
        {
            const auto& info = engine.info();
            number(info.driverAddr()); number(info.driverLength()); number(info.powerOnDelay());
            field(info.speedString());
            for (unsigned i = 0; i < engine.installedSIDs(); ++i) number(info.sidModel(i));
        }
    }
    return 0;
}
