// SPDX-License-Identifier: GPL-3.0-or-later
// Exercise the real USBSID-Pico stream and onboard player against synthetic USB data.
// D="$SRC/builders/usbsid-builder/driver/src"
// g++ -std=c++17 -O2 -pthread -DUSBSID_SID_STREAM -Itools/usbsid-test -I"$D" tools/usbsid-extended-reference.cpp -o usbsid-extended-reference
#include <libusb.h>
#if !defined(SIDPLAYFPNET_FAKE_LIBUSB) || !defined(USBSID_SID_STREAM)
#error "Use -DUSBSID_SID_STREAM and -Itools/usbsid-test, without linking libusb."
#endif
#include <condition_variable>
#include <deque>
#include <iostream>
#include <mutex>
#include <stdexcept>
#include "USBSID.cpp"
#include "USBSID_Manager.cpp"

using Bytes = std::vector<uint8_t>;

template<class... T>
static void record(const char *label, T... fields)
{
    std::cout << label;
    ((std::cout << ' ' << fields), ...);
    std::cout << '\n';
}

static std::string hexBytes(const uint8_t *data, size_t count)
{
    static const char digits[] = "0123456789ABCDEF";
    std::string text;
    for (size_t i = 0; i < count; ++i) {
        text += digits[data[i] >> 4];
        text += digits[data[i] & 15];
    }
    return text.empty() ? "-" : text;
}

struct Port {
    std::deque<libusb_transfer *> pending;
    int cancelled = 0;
    int session = 255;
} ports[3];

static int failedCommand, failedRead, submitFailure, infoLength = 16;
static bool shortRead, failClaim, failStart;
static char board(libusb_device_handle *h) { return h->device->serial[0]; }
static Port &port(libusb_device_handle *h) { return ports[board(h) - 'A']; }

int libusb_bulk_transfer(libusb_device_handle *h, uint8_t endpoint, uint8_t *data,
                         int length, int *actual, unsigned timeout)
{
    char id = board(h);
    *actual = 0;
    if (endpoint == 0x02) {
        h->last.assign(data, data + length);
        int n = (data[0] == 0xd2 && data[1] == failedCommand) ? -1 : length;
        record("out", id, +endpoint, timeout, hexBytes(data, length), n);
        if (n < 0) return LIBUSB_ERROR_TIMEOUT;
        *actual = n;
        return 0;
    }
    if (endpoint != 0x82) throw std::runtime_error("Wrong CDC IN endpoint");
    if (timeout == 15 || h->last.at(1) == failedRead) {
        record("in", id, +endpoint, timeout, length, "timeout");
        return LIBUSB_ERROR_TIMEOUT;
    }
    Bytes reply;
    switch (h->last[1]) {
    case 0x57: reply = {1}; break;
    case 0x39: reply = {1}; break;
    case 0x3a: reply = {0}; break;
    case 0x81: reply = {15}; break;
    case 0x80: reply = {100}; break;
    case 0x37: reply = {0x37,0x7f,0x10,0,0x30,0,0,0,0,0,0,0xff}; break;
    case 0x82: reply = {uint8_t(id == 'A' ? 0xc1 : id == 'B' ? 0x80 : 0x40)}; break;
    case 0xeb: reply = {0xfe, 0x12, 0x34, 0x56}; break;
    case 0xea: reply = {0x0b, 1, 2, 4, 7}; break;
    default: throw std::runtime_error("Unknown device query");
    }
    *actual = std::min(length, int(reply.size()) - (shortRead ? 1 : 0));
    std::memcpy(data, reply.data(), *actual);
    record("in", id, +endpoint, timeout, length, hexBytes(data, *actual));
    return 0;
}

int libusb_claim_interface(libusb_device_handle *h, int number)
{
    if (number != 7) return 0;
    record("claim", board(h), number, !failClaim);
    return failClaim ? LIBUSB_ERROR_BUSY : 0;
}

int libusb_release_interface(libusb_device_handle *h, int number)
{
    if (number != 7) return 0;
    auto &p = port(h);
    if (!p.pending.empty()) throw std::runtime_error("Released with transfers outstanding");
    record("release", board(h), number, p.cancelled);
    p.cancelled = 0;
    return 0;
}

int libusb_control_transfer(libusb_device_handle *h, uint8_t type, uint8_t request, uint16_t value,
                            uint16_t index, uint8_t *data, uint16_t length, unsigned timeout)
{
    auto &p = port(h);
    if (type & 0x80) {
        uint8_t info[16] = {1,63,0x34,0x12,4,0,0,0,0x0f,0,uint8_t(p.session),0,1,2,3,4};
        int n = std::min<int>(length, infoLength);
        if (n > 0) std::memcpy(data, info, n);
        record("info", board(h), +type, +request, value, index, length, timeout, n,
               hexBytes(data, n > 0 ? n : 0));
        return n < 0 ? LIBUSB_ERROR_TIMEOUT : n;
    }
    int result = (request == 0x10 && failStart) ? -1 : length;
    record("control", board(h), +type, +request, value, index, timeout, hexBytes(data, length), result);
    if (result < 0) return LIBUSB_ERROR_PIPE;
    if (request == 0x10) p.session = (p.session + 1) & 255;
    return result;
}

int libusb_submit_transfer(libusb_transfer *t)
{
    auto &p = port(t->handle);
    bool ok = submitFailure == 0 || --submitFailure != 0;
    record("submit", board(t->handle), +t->endpoint, t->length, t->timeout, ok);
    if (!ok) return LIBUSB_ERROR_IO;
    p.pending.push_back(t);
    return 0;
}

int libusb_cancel_transfer(libusb_transfer *t)
{
    auto &p = port(t->handle);
    auto found = std::find(p.pending.begin(), p.pending.end(), t);
    if (found == p.pending.end()) return LIBUSB_ERROR_NOT_FOUND;
    p.pending.erase(found);
    ++p.cancelled;
    t->status = LIBUSB_TRANSFER_CANCELLED;
    t->callback(t);
    return 0;
}

// Deliver completions to the native stream thread of the owning libusb context.
// The caller advances only when the callback (including any resubmit) has returned.
static std::mutex gate;
static std::condition_variable changed;
static libusb_transfer *ready;
int libusb_handle_events_timeout_completed(libusb_context *context, timeval *, int *)
{
    std::unique_lock<std::mutex> lock(gate);
    if (changed.wait_for(lock, std::chrono::milliseconds(2),
                         [=] { return ready && ready->handle->context == context; })) {
        auto *t = ready;
        t->callback(t);
        ready = nullptr;
        changed.notify_all();
    }
    return 0;
}

static void complete(int b, const Bytes &bytes, int status = LIBUSB_TRANSFER_COMPLETED)
{
    std::unique_lock<std::mutex> lock(gate);
    auto &queue = ports[b].pending;
    if (queue.empty()) throw std::runtime_error("No stream transfer queued");
    auto *t = queue.front();
    queue.pop_front();
    if (bytes.size() > size_t(t->length)) throw std::runtime_error("Oversized test packet");
    t->status = status;
    t->actual_length = int(bytes.size());
    std::copy(bytes.begin(), bytes.end(), t->buffer);
    record("packet", board(t->handle), status, hexBytes(bytes.data(), bytes.size()));
    ready = t;
    changed.notify_all();
    if (!changed.wait_for(lock, std::chrono::seconds(5), [] { return !ready; }))
        throw std::runtime_error("Stream callback did not return");
}

// Synthetic protocol bytes only. No file input, music or executable payload.
static void player(USBSID_Manager &driver)
{
    auto *a = driver.Board(0);
    auto *b = driver.Board(1);
    Bytes data(65537);
    for (size_t i = 0; i < data.size(); ++i) data[i] = uint8_t(i * 73 + 19);
    for (int length : {0, 1, 61, 62, 63, 124, 125, 513, 65535, 65537}) {
        int type = length % 3;
        auto *d = type == UPLOAD_FILE_PRG ? b : a;
        record("upload", length, type, d->USBSID_UploadTune(data.data(), length, uint8_t(type)));
    }
    for (int op : {0xd0, 0xd1, 0xd2, 0xd3}) {
        failedCommand = op;
        record("abort", op, a->USBSID_UploadTune(data.data(), 91, UPLOAD_FILE_SID));
    }
    failedCommand = 0;
    for (uint32_t ms : {0u, 1u, 0x89abcdefu, 0xffffffffu})
        record("duration", a->USBSID_PlayerSetPlaytime(ms));
    for (int song : {0, 255}) record("load", b->USBSID_PlayerLoad(uint8_t(song)));
    for (int op = SID_PLAYER_START; op <= SID_PLAYER_TWO; ++op)
        record("command", a->USBSID_PlayerCommand(uint8_t(op)));
    record("mute", a->USBSID_PlayerMute(0, 0, true));
    record("mute", a->USBSID_PlayerMute(4, 3, false));
    record("mute", b->USBSID_PlayerMute(1, 0, true));
    for (int mode = 0; mode < 4; ++mode) {
        shortRead = mode == 1;
        failedRead = mode == 2 ? SID_PLAYER_TIME : 0;
        failedCommand = mode == 3 ? SID_PLAYER_TIME : 0;
        // Keep the native return, including the signed 32-bit long on Windows.
        record("time", a->USBSID_PlayerTime());
        failedRead = mode == 2 ? SID_PLAYER_MUTED : 0;
        failedCommand = mode == 3 ? SID_PLAYER_MUTED : 0;
        uint8_t state[5] = {};
        bool valid = b->USBSID_PlayerMuted(state);
        record("muted", valid, hexBytes(state, 5));
    }
    failedCommand = 0;
}

static Bytes frame(int serial, int sid, int session, int size = 63)
{
    Bytes result(size);
    for (int i = 0; i < size; ++i) result[i] = uint8_t(serial * 11 + i * 7);
    result[0] = 0x53;
    result[1] = uint8_t(0x14 | sid | ((serial & 7) << 5));
    result[48] = uint8_t(session);
    return result;
}

static void snapshot(USBSID_Manager &driver, int boardIndex)
{
    auto *d = driver.Board(boardIndex);
    uint8_t mem[128];
    int mask = d->USBSID_GetSidMemory(mem);
    record("memory", boardIndex, mask, hexBytes(mem, sizeof(mem)));
    for (int sid = 0; sid < 4; ++sid) {
        USBSID_StreamState s{};
        bool ok = d->USBSID_GetStreamState(sid, &s);
        record("state", sid, ok, s.frames, s.tick, +s.flags, s.cycles, s.processed);
    }
    for (int reg : {0, 0x1b, 0x38, 0x5c, 0x7f, 0xff})
        record("cached", reg, driver.ReadCached(boardIndex, uint8_t(reg)));
    record("running", d->USBSID_StreamRunning(), d->USBSID_StreamErrors());
}

static void streams(USBSID_Manager &driver)
{
    auto *a = driver.Board(0);
    for (int i = 0; i < 2; ++i) record("features", a->USBSID_GetFeatures());
    for (int rate : {-1, 65536}) record("rate", a->USBSID_StreamStart(rate, 0));
    record("unsupported", driver.Board(1)->USBSID_StreamStart(100, 1));
    failClaim = true;
    record("busy", a->USBSID_StreamStart(500, 2));
    failClaim = false;
    for (int size : {-1, 10}) {
        infoLength = size;
        record("rejected", a->USBSID_StreamStart(500, 2));
    }
    infoLength = 16;
    submitFailure = 3;
    record("submit-failure", a->USBSID_StreamStart(500, 2));
    failStart = true;
    record("refused", a->USBSID_StreamStart(65535, 0xff));
    failStart = false;

    a->USBSID_SetStreamCallback([](const uint8_t *f, int n, void *) {
        record("callback", hexBytes(f, n));
    }, nullptr);
    infoLength = 11;
    record("start", a->USBSID_StreamStart(0x1234, 0xfd));
    for (int size : {10, 11, 16}) {
        infoLength = size;
        uint8_t info[16];
        std::fill_n(info, 16, 0xff);
        int rc = a->USBSID_StreamQuery(info);
        record("query", rc, hexBytes(info, 16));
    }
    snapshot(driver, 0);
    // Session 255 wraps to 0. Drop bad lengths, type and stale-session frames.
    complete(0, frame(1, 0, 0, 62));
    complete(0, frame(2, 0, 0, 64));
    auto other = frame(3, 0, 0);
    other[0] = 0x54;
    complete(0, other);
    complete(0, frame(4, 0, 255));
    complete(0, {}, LIBUSB_TRANSFER_TIMED_OUT);
    for (int i = 0; i < 5; ++i) complete(0, frame(i + 5, i % 4, 0));
    snapshot(driver, 0);
    a->USBSID_SetStreamCallback(nullptr, nullptr);
    submitFailure = 1;
    complete(0, frame(10, 1, 0));
    complete(0, {}, LIBUSB_TRANSFER_ERROR);
    snapshot(driver, 0);
    complete(0, {}, LIBUSB_TRANSFER_ERROR);
    complete(0, {}, LIBUSB_TRANSFER_ERROR);
    record("drained", a->USBSID_StreamRunning(), a->USBSID_StreamErrors());
    record("stop", a->USBSID_StreamStop());
    record("stop", a->USBSID_StreamStop());
    snapshot(driver, 0);

    record("all", driver.StreamStartAll(0));
    complete(0, frame(11, 0, 1));
    complete(2, frame(12, 2, 0));
    snapshot(driver, 0);
    snapshot(driver, 2);
    record("restart", a->USBSID_StreamStart(65535, 0x20));
    complete(0, frame(13, 1, 1));
    complete(0, frame(14, 3, 2));
    snapshot(driver, 0);
    complete(2, {}, LIBUSB_TRANSFER_NO_DEVICE);
    record("unplug", driver.BoardLost(2), driver.Board(2)->USBSID_StreamErrors());
    driver.StreamStopAll();
    record("gone", driver.Board(2)->USBSID_StreamStart(100, 1));
}

int main()
{
    USBSID_Manager driver;
    if (!driver.OpenAll({"A", "B", "C"}, true, true) || driver.BoardCount() != 3) return 1;
    player(driver);
    streams(driver);
    driver.CloseAll();
}

