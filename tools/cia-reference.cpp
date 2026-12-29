// SPDX-License-Identifier: GPL-2.0-or-later
// Standalone test oracle for libsidplayfp 3.3.0. Link with src/.libs/libsidplayfp.a.
// One scenario per line: model, TOD period, then cycle:register[=value] accesses.
// Cycles are decimal, registers and values hexadecimal. See CiaChecks.cs.
#include "c64/CIA/mos652x.h"
#include <iostream>
#include <sstream>
#include <string>

namespace {
using namespace libsidplayfp;

struct Marker final : Event
{
    bool reached = false;
    Marker() : Event("CPU access") {}
    void event() override { reached = true; }
};

struct Probe final : MOS652X
{
    explicit Probe(EventScheduler& scheduler) : MOS652X(scheduler) { reset(); }
    using MOS652X::read;
    using MOS652X::write;
    void interrupt(bool level) override
    {
        std::cout << (level ? '+' : '-') << eventScheduler.getTime(EVENT_CLOCK_PHI2) << ' ';
    }
};
}

int main()
{
    std::string line;
    while (std::getline(std::cin, line))
    {
        std::istringstream input(line);
        unsigned model, period;
        if (!(input >> model >> period) || model > 2 || !period) return 2;
        EventScheduler scheduler;
        Probe cia(scheduler);
        cia.setModel(static_cast<Probe::model_t>(model));
        cia.setDayOfTimeRate(period);
        std::string operation;
        int previous = 0;
        while (input >> operation)
        {
            const auto colon = operation.find(':');
            const auto equals = operation.find('=');
            if (colon == std::string::npos) return 2;
            const int cycle = std::stoi(operation);
            if (cycle < previous) return 2;
            Marker marker;
            scheduler.schedule(marker, cycle - previous, EVENT_CLOCK_PHI2);
            while (!marker.reached) scheduler.clock();
            previous = cycle;
            const auto reg = std::stoul(operation.substr(colon + 1), nullptr, 16);
            if (equals != std::string::npos)
                cia.write(reg, std::stoul(operation.substr(equals + 1), nullptr, 16));
            else
                std::cout << unsigned(cia.read(reg)) << ' ';
        }
        std::cout << '\n';
    }
}
