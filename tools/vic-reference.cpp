// SPDX-License-Identifier: GPL-2.0-or-later
// Regenerate the VIC-II trace constants in tests/Checks/VicChecks.cs.
// Point SRC at the src directory of a configured libsidplayfp v3.3.0 tree.
// c++ -std=c++17 -DHAVE_CXX17 -I"$SRC" vic-reference.cpp "$SRC/EventScheduler.cpp" "$SRC/c64/VIC_II/mos656x.cpp" -o vic-reference

#include "c64/VIC_II/mos656x.h"
#include <cstdint>
#include <iomanip>
#include <iostream>

using namespace libsidplayfp;

struct Marker final : Event
{
    Marker() : Event("CPU access") {}
    void event() override {}
};

class Probe final : public MOS656X
{
    EventScheduler& clock;
    Marker marker;
    std::uint64_t trace = 14695981039346656037ull;

    void record(unsigned kind, unsigned value)
    {
        const auto half = 2 * clock.getTime(clock.phase()) + clock.phase();
        trace = (trace ^ ((half << 10) | (kind << 8) | value)) * 1099511628211ull;
    }

    void interrupt(bool state) override { record(1, state); }
    void setBA(bool state) override { record(2, state); }

    void advance(unsigned cycles)
    {
        clock.schedule(marker, cycles, EVENT_CLOCK_PHI2);
        while (clock.isPending(marker))
            clock.clock();
    }

public:
    explicit Probe(EventScheduler& scheduler) : MOS656X(scheduler), clock(scheduler) {}

    std::uint64_t run(model_t model)
    {
        chip(model);
        advance(2);
        write(0x11, 0x13);
        write(0x1a, 9);
        write(0x15, 0xff);
        for (int v = 0; v < 8; v++)
            write(2*v+1, 8 + 27*v);

        for (int i = 0; i < 1536; i++)
        {
            advance(2 + (i*29) % 51);
            const auto data = static_cast<std::uint8_t>(i*73+17);
            switch (i % 11)
            {
                case 0: write(0x11, 0x10 | (data & 7)); break;
                case 1: triggerLightpen(); break;
                case 2: clearLightpen(); break;
                case 3: write(0x17, data); break;
                case 4: write(0x19, 9); break;
                case 5: write(0x12, read(0x12)); break;
                case 6: write(0x15, data); break;
            }
            for (int reg : {0x11, 0x12, 0x13, 0x14, 0x19})
                record(0, read(reg));
        }
        return trace;
    }
};

int main()
{
    for (int model = 0; model < 5; model++)
    {
        EventScheduler scheduler;
        Probe probe(scheduler);
        std::cout << std::hex << probe.run(static_cast<MOS656X::model_t>(model)) << '\n';
    }
}
