// SPDX-License-Identifier: GPL-2.0-or-later
// Optional test oracle. Link only with the pinned, unmodified upstream APIs.
// The .NET projects neither build nor load this executable.
#include <sidplayfp/SidTune.h>
#include <sidplayfp/SidTuneInfo.h>
#include <residfp/residfp.h>
#include "WaveformCalculator.h"
#include <cstdint>
#include <iostream>
#include <memory>
#include <string>
#include <vector>
#include "pcm_reference.h"
#include "filter_reference.h"
#include "player_reference.h"

static void table(rc_matrix_t matrix, int rows)
{
    for (int row = 0; row < rows; ++row)
        for (int x = 0; x < 4096; ++x)
            std::cout << (*matrix)[row][x] << '\n';
}

static void dumpTune(const std::string& hex)
{
    std::vector<uint8_t> file;
    for (size_t i = 0; i < hex.size(); i += 2)
        file.push_back(static_cast<uint8_t>(std::stoul(hex.substr(i, 2), nullptr, 16)));

    SidTune tune(file.data(), static_cast<uint_least32_t>(file.size()));
    if (!tune.getStatus())
    {
        std::cout << "-\n";
        return;
    }
    tune.selectSong(1);
    const auto* info = tune.getInfo();
    std::cout << info->loadAddr() << ' ' << info->initAddr() << ' ' << info->playAddr()
              << ' ' << info->songs() << ' ' << info->startSong()
              << ' ' << int(info->relocStartPage()) << ' ' << int(info->relocPages())
              << ' ' << info->fixLoad() << ' ' << info->fmOpl() << ' ' << info->hasPanning()
              << ' ' << info->panLayout() << ' ' << info->panMode() << ' ' << info->compatibility()
              << ' ' << info->clockSpeed() << ' ' << info->c64dataLen() << ' ' << info->sidChips();
    for (int i = 0; i < info->sidChips(); ++i)
        std::cout << ' ' << info->sidChipBase(i) << ' ' << info->sidModel(i) << ' ' << info->sidPanning(i);
    for (unsigned i = 1; i <= info->songs(); ++i)
    {
        tune.selectSong(i);
        std::cout << ' ' << info->songSpeed() << ' ' << info->songLength(i);
    }
    for (int i = 0; i < 3; ++i)
        std::cout << '|' << info->infoString(i);
    std::cout << '\n';
}

int main(int argc, char** argv)
{
    std::ios::sync_with_stdio(false);
    std::cin.tie(nullptr);
    if ((argc == 2 || argc == 5) && std::string(argv[1]) == "--player")
        return player_test::run(argc == 5 ? argv + 2 : nullptr);
    if (argc == 2 && std::string(argv[1]) == "--pcm")
        return pcm_test::run();
    if (argc == 2 && std::string(argv[1]) == "--filters")
        return filter_test::run();
    std::unique_ptr<reSIDfp::residfp> sid;
    char op;
    int a, b;
    while (std::cin >> op)
    {
        switch (op)
        {
        case 'T':
            table(reSIDfp::WaveformCalculator::getInstance()->getWaveTable(), 4);
            for (auto model : {reSIDfp::MOS6581, reSIDfp::CSG8580})
                for (auto strength : {reSIDfp::AVERAGE, reSIDfp::WEAK, reSIDfp::STRONG})
                    table(reSIDfp::WaveformCalculator::buildPulldownTable(model, strength), 5);
            break;
        case 'I':
        {
            std::string hex;
            std::cin >> hex;
            dumpTune(hex);
            break;
        }
        case 'N': sid.reset(new reSIDfp::residfp()); break;
        case 'M': std::cin >> a; sid->setChipModel(static_cast<reSIDfp::ChipModel>(a)); break;
        case 'F': std::cin >> a; sid->setCombinedWaveforms(static_cast<reSIDfp::CombinedWaveforms>(a)); break;
        case 'B': std::cin >> a; sid->enableStrongPS(a != 0); break;
        case 'Z': sid->reset(); break;
        case 'U': std::cin >> a >> b; sid->setPaddle(a, b); break;
        case 'W': std::cin >> a >> b; sid->write(a, b); break;
        case 'C': std::cin >> a; sid->clockDigital(a); break;
        case 'S': std::cin >> a; sid->clockSilent(a); break;
        case 'R': std::cin >> a; std::cout << int(sid->read(a)) << '\n'; break;
        case 'P': std::cin >> a; std::cout << int(sid->peek(a)) << '\n'; break;
        default: return 2;
        }
        if (!std::cin) return 3;
    }
    return 0;
}
