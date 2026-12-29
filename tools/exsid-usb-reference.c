// SPDX-License-Identifier: GPL-2.0-only
// Build with exsid-usb-reference.threaded.c and the pinned exSID 2.1.0 driver
// include path. Never opens a device. Only the FTDI wrapper is replaced.
#ifdef EXSID_THREADED
#define EXSID_TEST_NAME run_threaded
#define exSID_new thr_new
#define exSID_free thr_free
#define exSID_init thr_init
#define exSID_exit thr_exit
#define exSID_reset thr_reset
#define exSID_hwmodel thr_hwmodel
#define exSID_hwversion thr_hwversion
#define exSID_clockselect thr_clockselect
#define exSID_audio_op thr_audio_op
#define exSID_chipselect thr_chipselect
#define exSID_delay thr_delay
#define exSID_clkdwrite thr_clkdwrite
#define exSID_clkdread thr_clkdread
#define exSID_error_str thr_error_str
#else
#define EXSID_TEST_NAME run_sync
#define XSFW_WRAPDECL
#endif

#include "exSID.c"
#include <string.h>

#ifndef EXSID_THREADED
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

static int plus_model;
static int received;
static int opened;

static int open_device(void **handle, int vid, int pid, const char *description, const char *serial)
{
    if (vid != 0x403 || serial != NULL || pid != (plus_model ? 0x6015 : 0x6001) ||
        strcmp(description, plus_model ? "exSID+ USB" : "exSID USB") != 0) return -1;
    opened = 1;
    received = 0;
    *handle = &opened;
    return 0;
}

int xSfw_usb_setup(void *handle, int baudrate, int latency)
{
    return handle == &opened && baudrate == 2000000 && latency == 1 ? 0 : -1;
}

static int close_device(void *handle)
{
    if (handle != &opened || !opened) return -1;
    opened = 0;
    return 0;
}

static int write_data(void *handle, const unsigned char *data, int count)
{
    if (handle != &opened || !opened || count < 1 || count > 65535) abort();
    // Include each transfer boundary in the binary trace.
    putchar(count & 0xff);
    putchar(count >> 8);
    if (fwrite(data, 1, count, stdout) != (size_t)count) abort();
    return count;
}

static int read_data(void *handle, unsigned char *data, int count)
{
    if (handle != &opened || !opened || count < 1) abort();
    int i = received++;
    *data = i == 0 ? 0x42 : i == 1 ? 7 : (unsigned char)(0x85 + 37 * (i - 2));
    return 1; // split the hardware/firmware version across two reads
}

int xSfw_dlopen(void)
{
    xSfw_usb_open_desc = open_device;
    xSfw_usb_close = close_device;
    xSfw_read_data = read_data;
    xSfw_write_data = write_data;
    return 0;
}
void xSfw_dlclose(void) {}
#endif

int EXSID_TEST_NAME(int plus)
{
    void *device = exSID_new();
    if (!device || exSID_init(device) || exSID_hwmodel(device) != plus ||
        exSID_hwversion(device) != 0x4207) return 2;
    for (int i = 0; i < 6; ++i) exSID_audio_op(device, i);
    for (int i = 0; i < 3; ++i) exSID_clockselect(device, i);
    for (int i = 0; i < 3; ++i) exSID_chipselect(device, i);
    exSID_reset(device);
    exSID_clkdwrite(device, 0, 0x18, 15);
    exSID_delay(device, 0);
    exSID_delay(device, 11);
    uint8_t value = 15;
    for (int i = 0; i < 512; ++i)
    {
        if (i % 17 == 0) exSID_chipselect(device, i & 1);
        if (i % 13 == 0) exSID_delay(device, i * 43 % 503);
        if (i % 7 == 0)
        {
            int status = exSID_clkdread(device, i * 31 % 41, 0x19 + i % 4, &value);
#ifdef EXSID_THREADED
            if (status != -1) return 3;
#else
            if (status != 0) return 3;
#endif
        }
        else value = (uint8_t)(i * 59 + (i >> 2));
        exSID_clkdwrite(device, (i * 23 + 1) % 47, i % 25, value);
    }
    // Span multiple full output buffers, then put a second write on a boundary.
    for (int i = 0; i < 5; ++i)
    {
        exSID_delay(device, 65535);
        exSID_clkdwrite(device, i, 0x18, i);
    }
    exSID_reset(device);
    exSID_delay(device, plus ? 47617 : 39685);
    exSID_clkdwrite(device, 0, 0x15, 0x9d);
    exSID_audio_op(device, XS_AU_MUTE);
    int status = exSID_exit(device);
    exSID_free(device);
    return status ? 4 : 0;
}

#ifndef EXSID_THREADED
int run_threaded(int plus);
int main(void)
{
#ifdef _WIN32
    if (_setmode(_fileno(stdout), _O_BINARY) == -1) return 1;
#endif
    for (plus_model = 0; plus_model <= 1; ++plus_model)
    {
        if (run_sync(plus_model) || opened || received != 76) return 5;
        if (run_threaded(plus_model) || opened || received != 2) return 6;
    }
    return ferror(stdout) ? 7 : 0;
}
#endif
