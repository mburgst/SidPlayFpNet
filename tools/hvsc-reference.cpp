// SPDX-License-Identifier: GPL-2.0-or-later
// Persistent, test-only libsidplayfp 3.3.0 process for local differential tests.
// Each request is an independent cold start. Only immutable lookup tables and
// the optional host ROM images can be reused across requests.
#include <sidplayfp/sidplayfp.h>
#include <sidplayfp/SidTune.h>
#include <sidplayfp/SidConfig.h>
#include "builders/residfp-builder/residfp.h"
#include "builders/sidlite-builder/sidlite.h"
#include <array>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <vector>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace
{
static_assert(sizeof(short) == 2, "A 16-bit SID sample is required.");

struct Roms
{
    std::array<uint8_t, 8192> kernal, basic;
    std::array<uint8_t, 4096> character;

    template<size_t N>
    static bool read(const char* path, std::array<uint8_t, N>& bytes)
    {
        std::ifstream input(path, std::ios::binary);
        return input.read(reinterpret_cast<char*>(bytes.data()), N) &&
               input.peek() == std::char_traits<char>::eof();
    }
};

bool readAll(void* dest, size_t count)
{
    return std::fread(dest, 1, count, stdin) == count;
}

bool writeAll(const void* src, size_t count)
{
    return std::fwrite(src, 1, count, stdout) == count;
}

bool message(const char* text)
{
    const uint32_t size = static_cast<uint32_t>(std::strlen(text));
    return writeAll(&size, 4) && writeAll(text, size);
}

bool reject(uint32_t status, const char* text)
{
    const uint32_t header[] = {status, 0, 0, 0};
    return writeAll(header, sizeof header) && message(text);
}

bool playError(const char* text)
{
    const uint16_t marker = 0xffff;
    return writeAll(&marker, sizeof marker) && message(text);
}

bool compare(const std::vector<uint8_t>& file, uint32_t song, uint32_t lite,
             uint32_t blocks, uint32_t budget, const Roms* roms)
{
    // High bit selects a minimum duration in whole frames. Finish the last
    // block without splitting it so the two engines get identical calls.
    const bool duration = (blocks & 0x80000000u) != 0;
    uint32_t remaining = blocks & 0x7fffffffu;
    if (file.empty() || lite > 1 || !remaining || !budget || budget > 12000)
        return reject(4, "Invalid HVSC probe request");

    SidTune tune(file.data(), static_cast<uint_least32_t>(file.size()));
    if (!tune.getStatus()) return reject(2, tune.statusString());
    const uint32_t selected = tune.selectSong(song);
    ReSIDfpBuilder fp("reference");
    SIDLiteBuilder lightweight("lite");
    sidplayfp engine;
    if (roms) engine.setRoms(roms->kernal.data(), roms->basic.data(), roms->character.data());
    SidConfig config = engine.config();
    config.sidEmulation = lite ? static_cast<sidbuilder*>(&lightweight) : static_cast<sidbuilder*>(&fp);
    config.frequency = 48000;
    config.powerOnDelay = 0;
    if (!engine.config(config) || !engine.load(&tune)) return reject(3, engine.error());
    engine.initMixer(true);

    const uint32_t chips = engine.installedSIDs();
    const bool fm = engine.installedOpl();
    const uint32_t header[] = {0, chips, fm, selected};
    if (!writeAll(header, sizeof header)) return false;
    std::vector<short*> buffers(chips);
    engine.buffers(buffers.data());
    std::vector<std::array<uint8_t, 32>> registers(chips);
    // libsidplayfp's software builders allocate exactly 20 ms per channel.
    std::array<short, 2 * 960> mix;
    unsigned stalled = 0;
    while (remaining)
    {
        const int frames = engine.play(budget);
        if (frames < 0) return playError(engine.error());
        if (frames == 0 && ++stalled >= 1000) return playError("No audio frames for 1000 consecutive blocks");
        if (frames != 0) stalled = 0;
        if (frames > 960) return playError("SID frame count exceeds native capacity");
        for (uint32_t chip = 0; chip < chips; ++chip)
            if (!engine.getSidStatus(chip, registers[chip].data()))
                return playError("Unable to read SID registers");
        if (engine.mix(mix.data(), frames) != 2u * frames)
            return playError("Unexpected stereo sample count");

        const uint16_t timing[] = {static_cast<uint16_t>(frames), static_cast<uint16_t>(engine.getCia1TimerA())};
        if (!writeAll(timing, sizeof timing)) return false;
        const size_t bytes = frames * sizeof(short);
        for (uint32_t chip = 0; chip < chips; ++chip)
            if (!writeAll(registers[chip].data(), 32) || !writeAll(buffers[chip], bytes)) return false;
        if (fm && !writeAll(engine.oplBuffer(), bytes)) return false;
        if (!writeAll(mix.data(), 2 * bytes)) return false;
        const uint32_t consumed = duration ? static_cast<uint32_t>(frames) : 1;
        remaining = consumed < remaining ? remaining - consumed : 0;
    }
    return true;
}
}

int main(int argc, char** argv)
{
    // Framing and sample arrays on this pipe use the little-endian host layout.
    const uint16_t one = 1;
    if (*reinterpret_cast<const unsigned char*>(&one) != 1) return 1;
#ifdef _WIN32
    if (_setmode(_fileno(stdin), _O_BINARY) < 0 || _setmode(_fileno(stdout), _O_BINARY) < 0)
        return 1;
#endif
    static char output[65536];
    std::setvbuf(stdout, output, _IOFBF, sizeof output);
    Roms roms;
    if (argc != 1 && (argc != 4 || !Roms::read(argv[1], roms.kernal) ||
        !Roms::read(argv[2], roms.basic) || !Roms::read(argv[3], roms.character))) return 7;
    std::vector<uint8_t> file;
    for (;;)
    {
        // u32 byte count, SID bytes, u32 song / engine / blocks / event budget.
        uint32_t length, args[4];
        const size_t n = std::fread(&length, 1, 4, stdin);
        if (!n && std::feof(stdin)) return 0;
        if (n != 4 || length > 1024 * 1024) return 4;
        file.resize(length);
        if ((length && !readAll(file.data(), length)) || !readAll(args, sizeof args)) return 4;
        if (!compare(file, args[0], args[1], args[2], args[3], argc == 4 ? &roms : nullptr) ||
            std::fflush(stdout) != 0) return 5;
    }
}
