// SPDX-License-Identifier: GPL-2.0-only
// Compile libsidplayfp 3.3.0's actual builders against recording transports.
// No USB library, device handle, driver object or hardware access is used.
// g++ -std=c++17 -O2 -DHAVE_CONFIG_H -I"$SRC" tools/hardware-reference.cpp "$SRC/sidemu.cpp" "$SRC/EventScheduler.cpp" "$SRC/sidplayfp/sidbuilder.cpp" -o hardware-reference
#include "config.h"
#include <iostream>
#include <string>
#include <vector>

template<class... Values>
static void logOp(const char *op, Values... values)
{
    std::cout << op;
    ((std::cout << ' ' << +values), ...);
    std::cout << '\n';
}

// Use the upstream declarations for the exSID transport stubs.
#include "builders/exsid-builder/driver/exSID.h"
static int token;
void *exSID_new() { return &token; }
int exSID_init(void *) { logOp("open"); return 0; }
int exSID_exit(void *) { logOp("close"); return 0; }
void exSID_free(void *) {}
const char *exSID_error_str(void *) { return "test transport"; }
int exSID_reset(void *) { logOp("reset"); return 0; }
int exSID_clockselect(void *, int clock) { logOp("clock", clock); return 0; }
int exSID_audio_op(void *, int op) { logOp("audio", op); return 0; }
int exSID_chipselect(void *, int chip) { logOp("chip", chip); return 0; }
int exSID_delay(void *, uint_fast32_t n) { logOp("delay", n); return 0; }
int exSID_clkdwrite(void *, uint_fast32_t n, uint_least8_t reg, uint8_t value)
{
    logOp("write", n, reg, value);
    return 0;
}
int exSID_clkdread(void *, uint_fast32_t n, uint_least8_t reg, uint8_t *value)
{
    logOp("read", n, reg);
    *value = reg + 0x40;
    return 0;
}

// Substitute only the transport boundary for USBSID. The builder, emulation,
// scheduler, mute logic, selection, routing and timing all come from upstream.
#define _USBSID_H_
#define _USBSID_MANAGER_H_
namespace USBSID_NS
{
    struct USBSID_DeviceInfo { std::string serial; };
    enum clock_speeds { MHz = 1000000, pal = 985248, ntsc = 1022727, drean = 1023440, ntsc2 = 1022730 };
    constexpr clock_speeds clockSpeed[] = { MHz, pal, ntsc, drean, ntsc2 };
    constexpr int R_EU = 19656, R_US = 17096;
}

class USBSID_Manager
{
public:
    using BoardInfo = USBSID_NS::USBSID_DeviceInfo;
    struct LogicalSlot { int board_index, local_slot; };
    std::vector<BoardInfo> boards;
    std::vector<LogicalSlot> routes;
    static std::vector<BoardInfo> Enumerate() { return {{"A"}, {"B"}}; }
    bool OpenAll(const std::vector<std::string>& ids, bool threaded, bool timed)
    {
        if (!threaded || !timed) return false;
        for (auto& id : ids)
        {
            std::cout << "board " << (id.empty() ? "first" : id) << '\n';
            boards.push_back({id.empty() ? "A" : id});
        }
        if (boards.size() > 1) routes = {{0, 2}, {0, 0}, {1, 1}};
        return true;
    }
    void CloseAll() { logOp("close"); }
    int BoardCount() const { return int(boards.size()); }
    int TotalSIDs() const { return int(routes.size()); }
    const auto& Boards() const { return boards; }
    const auto& LogicalMap() const { return routes; }
    void ResetRingBufferAll() { logOp("discard"); }
    void ResetAllRegistersAll() { logOp("reset"); }
    void StartAll() { logOp("start"); }
    void UnMuteAll() { logOp("unmute"); }
    void FlushAll() { logOp("flush"); }
    void SetClockRateAll(long rate, bool suspend) { logOp("clock", rate, suspend); }
    int RingFreeBytes(int) { return 4096; }
    void WriteRingCycled(int sid, uint8_t reg, uint8_t value, uint16_t cycles)
    {
        logOp("write", sid, reg, value, cycles);
    }
};

#include "builders/exsid-builder/exsid-builder.cpp"
#include "builders/exsid-builder/exsid-emu.cpp"
#include "builders/usbsid-builder/usbsid-builder.cpp"
#include "builders/usbsid-builder/usbsid-emu.cpp"

using namespace libsidplayfp;

static void advance(EventScheduler& scheduler, unsigned target)
{
    struct Marker : Event { Marker() : Event("marker") {} void event() override {} } marker;
    scheduler.schedule(marker, target - scheduler.getTime(EVENT_CLOCK_PHI1), EVENT_CLOCK_PHI1);
    while (scheduler.isPending(marker)) scheduler.clock();
}

static sidemu* attach(sidbuilder& builder, EventScheduler& scheduler, float hz, bool newer)
{
    auto sid = builder.lock(&scheduler, newer ? SidConfig::MOS8580 : SidConfig::MOS6581, false);
    if (!sid) throw std::runtime_error(builder.error());
    sid->sampling(hz, 48000, SidConfig::INTERPOLATE);
    sid->reset();
    return sid;
}

static void ex(bool newer)
{
    EventScheduler scheduler;
    exSIDBuilder builder("exSID");
    auto sid = attach(builder, scheduler, newer ? 1000000.f : 985248.f, newer);
    advance(scheduler, 3);
    sid->poke(0x1e, 0x5c);
    for (int reg : {0, 0x1b, 3}) logOp("bus", sid->peek(reg));
    sid->voice(0, true);
    advance(scheduler, 65535);
    sid->poke(4, 0xff);
    logOp("bus", sid->peek(0x1c));
    sid->filter(false);
    sid->voice(3, true);
    advance(scheduler, 196607);
    sid->poke(0x17, 0xab);
    sid->poke(0x18, 0x70);
    logOp("bus", sid->peek(0x1b));
    advance(scheduler, 262143);
    sid->clock();
    builder.flush();
    scheduler.reset();
    sid->reset();
    for (int reg : {0x19, 0x1b}) logOp("bus", sid->peek(reg));
    builder.unlock(sid);
}

static void usb(bool multiple)
{
    EventScheduler scheduler;
    USBSIDBuilder builder("USBSID");
    if (multiple) builder.boards({"B", "A"});
    auto add = [&] { return attach(builder, scheduler, multiple ? 1022729.6f : 985248.5f, false); };
    auto first = add(), second = add(), third = add();
    auto fourth = multiple ? nullptr : add();
    advance(scheduler, 100);
    first->poke(1, 17);
    third->poke(2, 18);
    advance(scheduler, 101);
    second->poke(3, 19);
    advance(scheduler, 103);
    if (fourth) fourth->poke(4, 20);
    advance(scheduler, 109);
    builder.filter(false);
    second->voice(3, true);
    second->poke(0x17, 0xaf);
    second->poke(0x18, 0xd0);
    second->poke(0x1f, 0x65);
    logOp("bus", second->peek(0x1b));
    advance(scheduler, 69999);
    second->poke(5, 21);
    builder.unlock(first);
    advance(scheduler, 87000);
    third->poke(6, 22);
    auto replacement = add();
    advance(scheduler, 87123);
    replacement->poke(7, 23);
    builder.flush();
    advance(scheduler, 100000);
    builder.unlock(replacement);
    builder.unlock(second);
    builder.unlock(third);
    if (fourth) builder.unlock(fourth);
}

int main()
{
    ex(false);
    ex(true);
    usb(false);
    usb(true);
}
