// SPDX-License-Identifier: GPL-2.0-or-later
// 2026-12-29: Standalone bus and register trace for libsidplayfp 3.3.0.
// Build with -Isrc and src/.libs/libsidplayfp.a from that checkout.
// Like upstream tests/TestMos6510.cpp, expose private CPU state only to this probe.
// Copyright (C) 2020 Leandro Nini (upstream test fixture)
#include <array>
#include <cstdint>
#include <cstdio>
#include <iostream>
#include <memory>
#include <string>
#include <vector>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif
#include "EventScheduler.h"
#include "EventCallback.h"
#include "reloc65.h"
#include "c64/CPU/flags.h"
#define private public
#include "c64/CPU/mos6510.h"
#undef private
#include "c64/c64.h"

namespace {
using namespace libsidplayfp;
using Memory = std::array<uint8_t, 65536>;

struct Bus final : CPUDataBus
{
    Memory memory;
    bool trace = false;
    uint8_t cpuRead(uint_least16_t address) override
    {
        if (trace) std::cout << " R" << address << '=' << unsigned(memory[address]);
        return memory[address];
    }
    void cpuWrite(uint_least16_t address, uint8_t value) override
    {
        if (trace) std::cout << " W" << address << '=' << unsigned(value);
        memory[address] = value;
    }
};

void run(const Memory& seed, unsigned mode, unsigned op)
{
    EventScheduler scheduler;
    Bus bus;
    bus.memory = seed;
    unsigned start = mode & 1 ? 0x3008 : 0x20ef;
    bus.memory[start + 10] = uint8_t(op);
    MOS6510 cpu(scheduler, bus);
    scheduler.reset();
    cpu.reset();
    for (int i = 0; i < 13; ++i) scheduler.clock();

    std::cout << mode << ' ' << op;
    bus.trace = true;
    auto tick = [&]() {
        std::cout << " |";
        scheduler.clock();
        std::cout << " :" << cpu.cycleCount << ' ' << cpu.Register_ProgramCounter
                  << ' ' << unsigned(cpu.Register_Accumulator) << ' ' << unsigned(cpu.Register_X)
                  << ' ' << unsigned(cpu.Register_Y) << ' ' << unsigned(cpu.Register_StackPointer)
                  << ' ' << unsigned(cpu.flags.get());
    };
    tick(); // target opcode fetch
    if (mode == 6) cpu.triggerIRQ();
    if (mode == 7) cpu.triggerNMI();
    try
    {
        for (int i = 0; i < 8; ++i)
        {
            if (mode == 4 || mode == 5)
            {
                const int before = cpu.cycleCount;
                cpu.setRDY(false);
                tick();
                cpu.setRDY(true);
                if (cpu.cycleCount == before) tick();
            }
            else tick();
            if ((cpu.cycleCount & 7) == 0) break;
        }
    }
    catch (const MOS6510::haltInstruction&) { std::cout << " JAM"; }
    std::cout << '\n';
}

// Exercise the real MMU, the null SID bank, color RAM and open-bus reads.
// VIC/CIA registers have their own clocked tests, so leave those untouched.
int memoryMap()
{
#ifdef _WIN32
    if (_setmode(_fileno(stdout), _O_BINARY) == -1) return 1;
#endif
    c64 computer;
    auto& mmu = static_cast<MMU&>(computer.getMemInterface());
    std::array<uint8_t, 8192> basic{};
    std::array<uint8_t, 4096> chars{};
    for (unsigned i = 0; i < basic.size(); ++i) basic[i] = uint8_t(i * 73 + 21);
    for (unsigned i = 0; i < chars.size(); ++i) chars[i] = uint8_t(i * 83 + 17);
    mmu.setKernal(nullptr);
    mmu.setBasic(basic.data());
    mmu.setChargen(chars.data());
    computer.reset();
    for (unsigned i = 0; i < 65536; ++i) std::cout.put(char(mmu.cpuRead(i)));

    mmu.cpuWrite(0, 0x2f);
    for (int bank = 0; bank < 8; ++bank)
    {
        mmu.cpuWrite(1, 0x30 | bank);
        for (int pass = 0; pass < 2; ++pass)
        {
            std::cout.put(char(mmu.cpuRead(0))).put(char(mmu.cpuRead(1)));
            for (int addr = 0xa000; addr <= 0xffff; ++addr)
            {
                if ((addr >= 0xd000 && addr < 0xd400) || (addr >= 0xdc00 && addr < 0xde00)) continue;
                if (pass) mmu.cpuWrite(addr, uint8_t(addr * 29 + bank * 19));
                std::cout.put(char(mmu.cpuRead(addr)));
            }
        }
    }
    mmu.setBasic(nullptr);
    mmu.setChargen(nullptr);
    for (int pass = 0; pass < 2; ++pass)
    {
        if (pass) computer.reset();
        mmu.cpuWrite(0, 0x2f);
        mmu.cpuWrite(1, 0x33);
        for (int addr = 0xa000; addr < 0xc000; ++addr) std::cout.put(char(mmu.cpuRead(addr)));
        for (int addr = 0xd000; addr < 0xe000; ++addr) std::cout.put(char(mmu.cpuRead(addr)));
    }
    return std::cout ? 0 : 1;
}

// Compare the entire object, including updated high-byte fixups and globals.
int relocation()
{
#ifdef _WIN32
    if (_setmode(_fileno(stdout), _O_BINARY) == -1) return 1;
#endif
    const uint8_t driver[] = {
#include "psiddrv.bin"
    };
    auto emit = [](std::vector<uint8_t> image, int base) {
        int size = static_cast<int>(image.size());
        uint8_t *text = image.data();
        if (!reloc65(base).reloc(&text, &size)) return false;
        const auto start = text - image.data();
        std::cout.put(char(start)).put(char(start >> 8)).put(char(size)).put(char(size >> 8));
        std::cout.write(reinterpret_cast<const char*>(image.data()), image.size());
        return bool(std::cout);
    };
    for (int page = 4; page <= 255; ++page)
        if (!emit({std::begin(driver), std::end(driver)}, 256 * page - 10)) return 1;

    std::vector<uint8_t> fixture = {
        1, 0, 'o', '6', '5', 0, 0, 0, 0x37, 0x80, 6, 1, 0, 4, 6, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0
    };
    fixture.reserve(348);
    fixture.insert(fixture.end(), {3, 1, 2, 2, 3, 0}); // two options
    for (int i = 0; i < 268; ++i) fixture.push_back(uint8_t(i * 29 + 187));
    fixture.insert(fixture.end(), {
        1, 0, 0, 1, // one reference in read_undef's scan order
        1, 0x82, 2, 0x42, 0xfa, 1, 0x22, 1, 0x83, 2, 0x20, 0, 0, 255, 1, 0x22, 0,
        1, 0x82, 2, 0x42, 1, 1, 0x22, 1, 0x45, 0xfa, 0,
        2, 0, 's', 't', 'a', 'r', 't', 0, 2, 0xf0, 0xff, 'd', 0, 3, 9, 4
    });
    for (int base : {0, 1, 0x8037, 0x803d, 0xff00, 0xffff})
        if (!emit(fixture, base)) return 1;
    return 0;
}

// Binary pairs (A, P) for all immediate operands, A values and D/C inputs.
int arithmetic()
{
#ifdef _WIN32
    if (_setmode(_fileno(stdout), _O_BINARY) == -1) return 1;
#endif
    EventScheduler scheduler;
    Bus bus{};
    MOS6510 cpu(scheduler, bus);
    bus.memory[0xfffd] = 0x10;
    auto* program = bus.memory.data() + 0x1000;
    program[0] = 0xa9;
    program[6] = 0xea;
    for (int op : {0x69, 0xe9, 0x6b}) // ADC, SBC, ARR
    for (int decimal : {0xd8, 0xf8})
    for (int carry : {0x18, 0x38})
    for (int a = 0; a < 256; ++a)
    for (int value = 0; value < 256; ++value)
    {
        program[1] = uint8_t(a);
        program[2] = uint8_t(decimal);
        program[3] = uint8_t(carry);
        program[4] = uint8_t(op);
        program[5] = uint8_t(value);
        scheduler.reset();
        cpu.reset();
        scheduler.clock(9);
        std::cout.put(char(cpu.Register_Accumulator));
        std::cout.put(char(cpu.flags.get()));
    }
    return std::cout ? 0 : 1;
}
}

int main(int argc, char** argv)
{
    std::ios::sync_with_stdio(false);
    if (argc == 2 && std::string(argv[1]) == "--arithmetic") return arithmetic();
    if (argc == 2 && std::string(argv[1]) == "--reloc65") return relocation();
    if (argc == 2 && std::string(argv[1]) == "--memory") return memoryMap();
    if (argc != 1) return 2;
    // Eight combinations of flags, page crossing, zero-page wrap and stall state.
    constexpr uint8_t a[]  = {0, 0x7f, 0x80, 0xff, 0x49, 0x50, 0x99, 0xe3};
    constexpr uint8_t x[]  = {0, 1, 0x12, 0xff, 0x35, 0x91, 0x7f, 0xee};
    constexpr uint8_t y[]  = {0, 0x7f, 0x80, 0xff, 0x11, 1, 0x21, 0xc0};
    constexpr uint8_t lo[] = {0x7f, 0xff, 1, 0x32, 0x50, 0xe1, 0x7f, 0xc0};
    constexpr uint8_t hi[] = {0x20, 0xff, 0x7f, 0xd0, 0x4b, 0x33, 0x12, 0x90};
    Memory seed;
    for (unsigned mode = 0; mode < 8; ++mode)
    {
        for (unsigned i = 0; i < seed.size(); ++i)
            seed[i] = uint8_t(i * 29 + (i >> 8) * 19 + 0x71 + mode * 53);
        const unsigned start = mode & 1 ? 0x3008 : 0x20ef;
        seed[0xfffc] = uint8_t(start);
        seed[0xfffd] = uint8_t(start >> 8);
        seed[4] = uint8_t(mode * 0x43);
        const uint8_t prefix[] = {0xa2, x[mode], 0xa0, y[mode], 0xa9, a[mode], 0x24, 4,
            uint8_t(mode & 1 ? 0x38 : 0x18), uint8_t(mode & 2 ? 0xf8 : 0xd8), 0, lo[mode], hi[mode]};
        for (unsigned i = 0; i < sizeof(prefix); ++i) seed[start + i] = prefix[i];
        for (unsigned op = 0; op < 256; ++op) run(seed, mode, op);
    }
}
