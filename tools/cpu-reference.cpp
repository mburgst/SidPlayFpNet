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
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif
#include "EventScheduler.h"
#include "EventCallback.h"
#include "c64/CPU/flags.h"
#define private public
#include "c64/CPU/mos6510.h"
#undef private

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
