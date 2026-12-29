// SPDX-License-Identifier: GPL-2.0-or-later
// End-to-end test process. Drive the public C++ player, builder and mixer APIs.
#pragma once
#include <sidplayfp/sidplayfp.h>
#include <sidplayfp/SidConfig.h>
#include "builders/residfp-builder/residfp.h"
#include "builders/sidlite-builder/sidlite.h"
#include <fstream>
#include <memory>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace player_test
{
inline std::vector<uint8_t> program;
inline void loadProgram(const char*, std::vector<uint8_t>& data) { data = program; }

inline void word(int value)
{
    std::cout.put(static_cast<char>(value & 255));
    std::cout.put(static_cast<char>((value >> 8) & 255));
}

inline bool rom(const char* path, std::vector<uint8_t>& data)
{
    std::ifstream input(path, std::ios::binary);
    input.read(reinterpret_cast<char*>(data.data()), data.size());
    return input && input.peek() == std::char_traits<char>::eof();
}

inline int run(char** roms)
{
#ifdef _WIN32
    _setmode(_fileno(stdout), _O_BINARY);
#endif
    std::string hex;
    std::vector<uint8_t> kernal(8192), basic(8192), character(4096);
    if (roms && (!rom(roms[0], kernal) || !rom(roms[1], basic) || !rom(roms[2], character)))
        return 7;
    int song, rate, delay, model, force, cia, sid, forceSid, boost, method, stereo, zeroXY, lite, opl, forceOpl, blocks;
    while (std::cin >> hex >> song >> rate >> delay >> model >> force >> cia >> sid
                    >> forceSid >> boost >> method >> stereo >> zeroXY >> lite >> opl >> forceOpl >> blocks)
    {
        std::string name;
        const auto split = hex.find(':');
        if (split != std::string::npos)
        {
            name = hex.substr(0, split);
            hex.erase(0, split + 1);
        }
        std::vector<uint8_t> file;
        for (size_t i = 0; i < hex.size(); i += 2)
            file.push_back(static_cast<uint8_t>(std::stoul(hex.substr(i, 2), nullptr, 16)));
        std::unique_ptr<SidTune> holder;
        if (name.empty()) holder = std::make_unique<SidTune>(file.data(), static_cast<uint_least32_t>(file.size()));
        else
        {
            program.swap(file);
            holder = std::make_unique<SidTune>(loadProgram, name.c_str());
        }
        auto& tune = *holder;
        if (!tune.getStatus()) { std::cerr << tune.statusString(); return 2; }
        tune.selectSong(song);
        if (rate < 8000 || rate > (lite ? 48000 : 192000)) return 8;
        ReSIDfpBuilder builder("reference");
        SIDLiteBuilder lightweight("lite");
        sidplayfp engine;
        if (roms) engine.setRoms(kernal.data(), basic.data(), character.data());
        SidConfig cfg = engine.config();
        cfg.sidEmulation = lite ? static_cast<sidbuilder*>(&lightweight) : static_cast<sidbuilder*>(&builder);
        cfg.oplModel = opl == 1 ? SidConfig::YM3526 : SidConfig::YM3812;
        cfg.forceOpl = forceOpl;
        cfg.frequency = rate;
        cfg.powerOnDelay = delay;
        cfg.defaultC64Model = static_cast<SidConfig::c64_model_t>(model);
        cfg.forceC64Model = force;
        cfg.ciaModel = static_cast<SidConfig::cia_model_t>(cia);
        cfg.defaultSidModel = static_cast<SidConfig::sid_model_t>(sid);
        cfg.forceSidModel = forceSid;
        cfg.digiBoost = boost;
        cfg.samplingMethod = static_cast<SidConfig::sampling_method_t>(method);
        engine.zeroXyHack(zeroXY);
        if (!engine.config(cfg) || !engine.load(&tune)) { std::cerr << engine.error(); return 3; }
        engine.initMixer(stereo);
        if (engine.installedOpl() != (forceOpl || tune.getInfo()->fmOpl())) return 9;
        std::vector<short*> chips(engine.installedSIDs());
        engine.buffers(chips.data());
        std::vector<short> mix(16384);
        word(static_cast<int>(chips.size()));
        for (int i = 0; i < blocks; ++i)
        {
            unsigned int budget;
            if (!(std::cin >> budget)) return 4;
            int frames = engine.play(budget);
            if (frames < 0) { std::cerr << engine.error(); return 5; }
            word(frames);
            word(engine.getCia1TimerA());
            for (size_t index = 0; index < chips.size(); ++index)
            {
                uint8_t regs[32] = {};
                if (!engine.getSidStatus(static_cast<unsigned int>(index), regs)) return 6;
                std::cout.write(reinterpret_cast<const char*>(regs), sizeof regs);
                for (int j = 0; j < frames; ++j) word(chips[index][j]);
            }
            if (engine.installedOpl())
            {
                const short* fm = engine.oplBuffer();
                for (int j = 0; j < frames; ++j) word(fm[j]);
            }
            unsigned int count = engine.mix(mix.data(), frames);
            for (unsigned int j = 0; j < count; ++j) word(mix[j]);
        }
    }
    return 0;
}
}
