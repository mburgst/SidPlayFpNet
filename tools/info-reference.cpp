// SPDX-License-Identifier: GPL-2.0-or-later
// Query libsidplayfp 3.3.0's public SidInfo through the player. No ROM files
// are embedded or written. Inputs are supplied through the local stdin pipe.
#include "sidplayfp/sidplayfp.h"
#include "sidplayfp/SidConfig.h"
#include "sidplayfp/SidInfo.h"
#include "sidplayfp/SidTune.h"
#include "builders/sidlite-builder/sidlite.h"
#include <cstdint>
#include <iostream>
#include <string>
#include <vector>

namespace
{
bool readBytes(std::vector<uint8_t>& bytes, size_t size)
{
    std::string hex;
    if (!(std::cin >> hex)) return false;
    if (hex == "-") return true;
    if (hex.size() != 2 * size) return false;
    for (size_t i = 0; i < hex.size(); i += 2)
        bytes.push_back(static_cast<uint8_t>(std::stoul(hex.substr(i, 2), nullptr, 16)));
    return true;
}

void dump(const SidInfo& info)
{
    std::cout << info.driverAddr() << '|' << info.driverLength() << '|' << info.powerOnDelay()
              << '|' << info.speedString() << '|' << info.kernalDesc() << '|' << info.basicDesc()
              << '|' << info.chargenDesc() << '|' << info.numberOfSIDs();
    for (unsigned i = 0; i <= info.numberOfSIDs(); ++i)
        std::cout << '|' << static_cast<int>(info.sidModel(i));
    std::cout << '\n';
}
}

int main()
{
    std::ios::sync_with_stdio(false);
    std::cin.tie(nullptr);
    char op;
    while (std::cin >> op)
    {
        SIDLiteBuilder lite("info");
        sidplayfp engine;
        if (op == 'I')
        {
            const SidInfo& info = engine.info();
            std::cout << info.name() << '|' << info.version() << '|' << info.numberOfCredits();
            for (unsigned i = 0; i <= info.numberOfCredits(); ++i)
            {
                std::cout << '|';
                for (char c : std::string(info.credits(i)))
                    if (c == '\n') std::cout << "\\n";
                    else std::cout << c;
            }
            std::cout << '\n';
            dump(info);
        }
        else if (op == 'R')
        {
            std::vector<uint8_t> kernal, basic, chargen;
            if (!readBytes(kernal, 8192) || !readBytes(basic, 8192) || !readBytes(chargen, 4096))
                return 2;
            engine.setRoms(kernal.empty() ? nullptr : kernal.data(), basic.empty() ? nullptr : basic.data(),
                           chargen.empty() ? nullptr : chargen.data());
            dump(engine.info());
            engine.setRoms(nullptr);
            dump(engine.info());
        }
        else if (op == 'T')
        {
            std::vector<uint8_t> data;
            int song, delay, model, forceClock, forceSid, silent;
            if (!readBytes(data, 128) || data.empty()
                || !(std::cin >> song >> delay >> model >> forceClock >> forceSid >> silent)) return 3;
            SidTune tune(data.data(), static_cast<uint_least32_t>(data.size()));
            if (!tune.getStatus()) return 4;
            tune.selectSong(song);
            SidConfig cfg = engine.config();
            cfg.sidEmulation = silent ? nullptr : &lite;
            cfg.powerOnDelay = delay;
            cfg.defaultC64Model = static_cast<SidConfig::c64_model_t>(model);
            cfg.forceC64Model = forceClock;
            cfg.defaultSidModel = SidConfig::MOS8580;
            cfg.forceSidModel = forceSid;
            if (!engine.config(cfg) || !engine.load(&tune))
            {
                std::cerr << engine.error();
                return 5;
            }
            dump(engine.info());
        }
        else return 6;
    }
}
