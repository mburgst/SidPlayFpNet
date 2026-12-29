// SPDX-License-Identifier: GPL-3.0-or-later
// Native differential fixture for the USBSID-Pico driver in libsidplayfp 3.3.0.
// D="$SRC/builders/usbsid-builder/driver/src"
// g++ -std=c++17 -O2 -pthread -Itools/usbsid-test -I"$D" tools/usbsid-usb-reference.cpp -o usbsid-usb-reference
// Include both original implementations. The recording libusb header is mandatory.
#include <libusb.h>
#ifndef SIDPLAYFPNET_FAKE_LIBUSB
#error "Compile with -Itools/usbsid-test. No USB library or physical board is required."
#endif
#include <condition_variable>
#include <iostream>
#include <mutex>
#include <stdexcept>
#include "USBSID.cpp"
#include "USBSID_Manager.cpp"

using Bytes = std::vector<uint8_t>;
static std::mutex gate;
static std::condition_variable done;
static int delivered;
static std::atomic_bool suppressWrites{false};

static std::string hexBytes(const uint8_t *data, size_t count)
{
    static const char digits[] = "0123456789ABCDEF";
    std::string out;
    for (size_t i = 0; i < count; ++i) {
        out += digits[data[i] >> 4];
        out += digits[data[i] & 15];
    }
    return out.empty() ? "-" : out;
}

static Bytes reply(char serial, const Bytes &command)
{
    if (command.at(0) == 0xd2) {
        switch (command.at(1)) {
        case 0x57: return {uint8_t(serial - 'A')};
        case 0x39: return {uint8_t(serial == 'A' ? 3 : 2)};
        case 0x3a: return {uint8_t(serial == 'A' ? 3 : 0)};
        case 0x81: return {15};
        case 0x80:
            if (serial == 'B') {
                Bytes version{0x80, 9, '0', '.', '7', '.', '1', '-', 'r', 'c', '1'};
                version.resize(64);
                return version;
            }
            return {uint8_t(serial == 'A' ? 81 : 100)};
        case 0x37:
            // Sparse mixed addresses, duplicate legacy IDs, mirrored sockets.
            if (serial == 'A') return {0x37,0x7f,0x11,1,0x23,0x10,0,0x40,2,3,4,0xff};
            if (serial == 'B') return {0x37,0x7f,0x10,0,0x30,0x10,1,0x20,0,0,0,0xff};
            return {0x37,0x7f,0x10,0,0x20,0x10,0,0x30,1,1,1,0xff};
        }
    }
    if ((command[0] & 0xc0) != 0x40) throw std::runtime_error("Unexpected read command");
    int n = command[0] & 63;
    if (n == 0) n = 1;
    if (n == 7) n = 4;  // short batch response, driver must read the tail separately
    Bytes bytes(n);
    for (int i = 0; i < n; ++i) bytes[i] = uint8_t(command.at(i + 1) ^ serial ^ 0xa5);
    return bytes;
}

int libusb_control_transfer(libusb_device_handle *h, uint8_t type, uint8_t request, uint16_t value,
                            uint16_t index, uint8_t *data, uint16_t length, unsigned timeout)
{
    std::cout << "control " << h->device->serial << ' ' << +type << ' ' << +request << ' ' << value
              << ' ' << index << ' ' << timeout << ' ' << hexBytes(data, length) << '\n';
    return length;
}

int libusb_bulk_transfer(libusb_device_handle *h, uint8_t endpoint, uint8_t *data, int length,
                         int *actual, unsigned timeout)
{
    std::lock_guard<std::mutex> guard(gate);
    char serial = h->device->serial[0];
    if (timeout == 15 && endpoint == 0x82) {
        std::cout << "drain " << serial << ' ' << +endpoint << ' ' << length << ' ' << timeout << '\n';
        *actual = 0;
        return LIBUSB_ERROR_TIMEOUT;
    }
    // Both implementations use an unbounded bulk timeout by default.
    if (timeout != 0) throw std::runtime_error("Unexpected native CDC timeout");
    if (endpoint == 0x02) {
        h->last.assign(data, data + length);
        *actual = length;
        std::cout << "out " << serial << ' ' << +endpoint << ' ' << hexBytes(data, length) << '\n';
        if ((data[0] & 0xc0) == 0x80) {
            delivered += (data[0] & 63) / 4;
            done.notify_one();
            if (suppressWrites) return LIBUSB_ERROR_IO;
        }
    } else if (endpoint == 0x82) {
        auto bytes = reply(serial, h->last);
        *actual = std::min(int(bytes.size()), length);
        std::memcpy(data, bytes.data(), *actual);
        std::cout << "in " << serial << ' ' << +endpoint << ' ' << length << ' ' << hexBytes(data, *actual) << '\n';
    } else throw std::runtime_error("Unexpected endpoint");
    return 0;
}

static void burst(USBSID_Manager &driver, int sid, int count, bool batch)
{
    static int expected = 0;
    static const uint16_t delays[] = {0, 1, 255, 256, 0xdead, 65535};
    Bytes payload;
    for (int i = 0; i < count; ++i) {
        uint8_t reg = (13 * i + sid) & 127;
        uint8_t data = uint8_t(i * 83 + 17);
        uint16_t cycles = delays[i % 6];
        if (batch)
            payload.insert(payload.end(), {reg, data, uint8_t(cycles >> 8), uint8_t(cycles)});
        else
            driver.WriteRingCycled(sid, reg, data, cycles);
    }
    if (batch) driver.WriteRingCycledN(sid, payload.data(), count);
    driver.FlushBoard(sid);
    expected += count;
    // The real driver thread drains its own ring. Synchronize on the actual
    // register count at the USB boundary instead of guessing a sleep duration.
    std::unique_lock<std::mutex> lock(gate);
    if (!done.wait_for(lock, std::chrono::seconds(10), [] { return delivered >= expected; }))
        throw std::runtime_error("USBSID driver failed to flush in time");
    std::cout << "free " << sid << ' ' << driver.RingFreeBytes(sid) << '\n';
}

int main()
{
    USBSID_Manager driver;
    for (const auto &device : driver.Enumerate())
        std::cout << "found " << device.serial << '\n';
    if (!driver.OpenAll({"A", "B", "C"}, true, true)) return 1;
    std::cout << "opened " << driver.BoardCount() << ' ' << driver.TotalSIDs() << '\n';
    for (const auto &board : driver.Boards())
        std::cout << "board " << board.serial << ' ' << board.numsids << ' ' << board.fmoplsid << ' '
                  << board.pcbversion << ' ' << driver.FirmwareVersionInt(board.index) << '\n';
    for (auto slot : driver.LogicalMap())
        std::cout << "slot " << slot.board_index << ' ' << slot.local_slot << ' ' << slot.sid_type << '\n';

    driver.ResetAllRegistersAll();
    driver.UnMuteAll();
    driver.MuteAll();
    driver.SetMutedAll(true);
    driver.SetMutedAll(false);
    for (int hz : {985248, 985248, 1022727, 1023440, 1022730, 1000000})
        driver.SetClockRateAll(hz, true);
    driver.SetClockRateAll(1000000, false, true);

    auto threaded = driver.Read(3, 0x1b);
    std::cout << "threaded " << +threaded << '\n';
    auto single = driver.Board(1)->USBSID_SingleRead(0x3b);
    std::cout << "single " << +single << '\n';
    for (int sid : {0, 3, 5}) {
        for (int count : {1, 7, 63}) {
            Bytes regs(count), bytes(count);
            for (int i = 0; i < count; ++i) regs[i] = (i * 3 + 25) & 127;
            int n = driver.ReadMulti(sid, regs.data(), bytes.data(), count);
            std::cout << "read " << sid << ' ' << n << ' ' << hexBytes(bytes.data(), bytes.size()) << '\n';
        }
    }

    // The 64-byte low-water mark makes the initial discard deterministic.
    driver.WriteRingCycled(0, 1, 2, 3);
    std::cout << "queued " << driver.RingFreeBytes(0) << '\n';
    driver.ResetRingBufferAll();
    for (int n : {1, 14, 15, 16, 31, 1500, 700}) burst(driver, 0, n, false);
    burst(driver, 3, 41, true);
    burst(driver, 5, 37, true);
    driver.FlushAll();
    driver.StartAll();
    std::cout << "lost " << driver.AnyBoardLost() << '\n';
    suppressWrites = true;
    for (int i = 0; i < 3; ++i) burst(driver, 3, 1, false);
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(5);
    while (!driver.AnyBoardLost() && std::chrono::steady_clock::now() < deadline)
        std::this_thread::yield();
    std::cout << "loss " << driver.AnyBoardLost() << ' ' << driver.BoardLost(0) << ' '
              << driver.BoardLost(1) << ' ' << driver.BoardLost(2) << '\n';
    driver.CloseAll();
    std::cout << "closed " << driver.BoardCount() << ' ' << driver.TotalSIDs() << '\n';
}
