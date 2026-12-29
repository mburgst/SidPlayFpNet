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

static void dumpBytes(const void* ptr, size_t count)
{
    const auto* bytes = static_cast<const uint8_t*>(ptr);
    constexpr char digits[] = "0123456789ABCDEF";
    for (size_t i = 0; i < count; ++i)
        std::cout << digits[bytes[i] >> 4] << digits[bytes[i] & 15];
    std::cout << '\n';
}

// Cross-restore snapshots through the public libresidfp API. Configure every
// optional tuning field because 1.3.1 does not initialize its Params block.
static bool stateTest(int model, int method, const std::string& managed)
{
    reSIDfp::residfp chip;
    chip.setChipModel(static_cast<reSIDfp::ChipModel>(model));
    chip.setCombinedWaveforms(reSIDfp::WEAK);
    chip.enableStrongPS(true);
    chip.setDacLeakage(0.63);
    chip.setOffset6581(0.8);
    chip.setDCBRes(0.31);
    chip.setFilter6581Curve(0.42);
    chip.setFilter8580Curve(0.57);
    chip.setFilter6581Range(0.37);
    chip.set6581caps(reSIDfp::CAPS330);
    chip.noiseLevel(7);
    chip.setSamplingParameters(985248, static_cast<reSIDfp::SamplingMethod>(method), 48000);
    chip.setPaddle(0x35, 0xab);
    chip.input(-9137);
    chip.write(0x01, 0xb7);
    chip.write(0x04, 0x81);
    chip.write(0x08, 0x8b);
    chip.write(0x0a, 6);
    chip.write(0x0b, 0x63);
    chip.write(0x0f, 0xe9);
    chip.write(0x14, 0xc3);
    chip.write(0x12, 0x15);
    chip.write(0x16, 0x7e);
    chip.write(0x17, 0xaf);
    chip.write(0x18, 0x3f);
    short samples[4099];
    chip.clock(samples, method == reSIDfp::NONE ? 4093 : 211);
    chip.write(0x15, 5);
    chip.clock(7u, samples);
    const int size = chip.stateSize();
    if (size != (method == reSIDfp::RESAMPLE ? 33384 : 616) ||
        managed.size() != 2u * size) return false;
    std::vector<char> image(size);
    if (chip.saveState(image.data(), size) != size) return false;
    // Omit unspecified padding and fields of inactive resamplers only.
    auto clear = [&](int start, int end) { std::fill(image.begin()+start, image.begin()+end, 0); };
    clear(20, 24); clear(35, 36); clear(261, 262); clear(274, 276);
    clear(399, 400); clear(540, 544); clear(612, 616);
    if (method != reSIDfp::DECIMATE) clear(572, 584);
    if (method != reSIDfp::NONE) clear(584, 588);
    if (method != reSIDfp::RESAMPLE) clear(588, 612);
    dumpBytes(image.data(), image.size());
    // Only import the managed image if it matches all defined native fields.
    for (int i = 0; i < size; ++i)
    {
        char transferred = static_cast<char>(std::stoul(managed.substr(2*i, 2), nullptr, 16));
        if (image[i] != transferred)
        {
            std::cout << "-\n";
            return true;
        }
        image[i] = transferred;
    }
    reSIDfp::residfp receiver;
    receiver.noiseLevel(6);
    receiver.restoreState(image.data(), size);
    int n = receiver.clock(2053u, samples);
    receiver.write(0x12, 0x14);
    receiver.input(7259);
    receiver.write(0x18, 0x5d);
    n += receiver.clock(2046u, samples + n);
    dumpBytes(samples, n * sizeof(short));
    return true;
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
        case 'K':
        {
            std::string hex;
            std::cin >> a >> b >> hex;
            if (!stateTest(a, b, hex)) return 4;
            break;
        }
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
