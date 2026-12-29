// SPDX-License-Identifier: GPL-2.0-or-later
// Compare public file loading, metadata, fingerprints, C64 data and all 64 KiB of RAM.
#include <sidplayfp/SidTune.h>
#include <sidplayfp/SidTuneInfo.h>
#include "sidmemory.h"
#include <cstdint>
#include <cstring>
#include <iostream>
#include <string>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

struct Memory final : libsidplayfp::sidmemory
{
    uint8_t bytes[65536];
    Memory() { std::memset(bytes, 0xa5, sizeof bytes); }
    uint8_t readMemByte(uint_least16_t p) override { return bytes[p]; }
    uint_least16_t readMemWord(uint_least16_t p) override
        { return bytes[p] | (bytes[(p+1)&65535] << 8); }
    void writeMemByte(uint_least16_t p, uint8_t v) override { bytes[p] = v; }
    void writeMemWord(uint_least16_t p, uint_least16_t v) override
        { bytes[p] = v & 255; bytes[(p+1)&65535] = v >> 8; }
    void fillRam(uint_least16_t p, uint8_t v, unsigned int n) override
        { if (n > sizeof bytes - p) throw 1; std::memset(bytes + p, v, n); }
    void fillRam(uint_least16_t p, const uint8_t* src, unsigned int n) override
        { if (n > sizeof bytes - p) throw 1; std::memcpy(bytes + p, src, n); }
    void installResetHook(uint_least16_t) override {}
    void installBasicTrap(uint_least16_t) override {}
    void setBasicSubtune(uint8_t) override {}
    void setKernal(const uint8_t*) override {}
    void setBasic(const uint8_t*) override {}
    void setChargen(const uint8_t*) override {}
};

static void integer(uint32_t n)
{
    for (unsigned i = 0; i < 32; i += 8) std::cout.put(static_cast<char>(n >> i));
}

static void field(const char* s)
{
    if (!s) { integer(UINT32_MAX); return; }
    const auto n = std::strlen(s);
    integer(n);
    std::cout.write(s, n);
}

int main()
{
#ifdef _WIN32
    _setmode(_fileno(stdout), _O_BINARY);
#endif
    std::string path;
    while (std::getline(std::cin, path))
    {
        SidTune tune(path.c_str());
        integer(tune.getStatus());
        if (!tune.getStatus()) continue;
        tune.selectSong(0);
        const auto* t = tune.getInfo();
        field(t->formatString()); field(t->path()); field(t->dataFileName()); field(t->infoFileName());
        integer(t->dataFileLen()); integer(t->c64dataLen());
        integer(t->loadAddr()); integer(t->initAddr()); integer(t->playAddr());
        integer(t->songs()); integer(t->startSong()); integer(t->songSpeed()); integer(t->clockSpeed());
        integer(t->compatibility()); integer(t->fixLoad()); integer(t->sidChips());
        for (int i = 0; i < t->sidChips(); ++i)
        {
            integer(t->sidChipBase(i)); integer(t->sidModel(i)); integer(t->sidPanning(i));
        }
        integer(t->numberOfInfoStrings());
        for (unsigned i = 0; i < t->numberOfInfoStrings(); ++i) field(t->infoString(i));
        integer(t->numberOfCommentStrings());
        for (unsigned i = 0; i < t->numberOfCommentStrings(); ++i) field(t->commentString(i));
        field(tune.createMD5()); field(tune.createMD5New());
        std::cout.write(reinterpret_cast<const char*>(tune.c64Data()), t->c64dataLen());
        Memory mem;
        if (!tune.placeSidTuneInC64mem(mem)) return 3;
        std::cout.write(reinterpret_cast<const char*>(mem.bytes), sizeof mem.bytes);
    }
    return std::cout ? 0 : 2;
}
