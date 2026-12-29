// SPDX-License-Identifier: GPL-3.0-or-later
// Test-only libusb boundary for USBSID.cpp. Never opens a device.
// This is a minimal fixture, not an ABI-compatible libusb implementation.
#pragma once
#define SIDPLAYFPNET_FAKE_LIBUSB 1
#define LIBUSB_CALL

#include <algorithm>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <string>
#include <sys/time.h>
#include <sys/types.h>
#include <vector>

enum libusb_error {
    LIBUSB_ERROR_IO = -1, LIBUSB_ERROR_NO_DEVICE = -4, LIBUSB_ERROR_NOT_FOUND = -5,
    LIBUSB_ERROR_BUSY = -6, LIBUSB_ERROR_TIMEOUT = -7, LIBUSB_ERROR_OVERFLOW = -8,
    LIBUSB_ERROR_PIPE = -9, LIBUSB_ERROR_NOT_SUPPORTED = -12
};
enum {
    LIBUSB_OPTION_LOG_LEVEL, LIBUSB_TRANSFER_COMPLETED = 0, LIBUSB_TRANSFER_CANCELLED = 3,
    LIBUSB_TRANSFER_NO_DEVICE = 5, LIBUSB_TRANSFER_ERROR = 1, LIBUSB_TRANSFER_TIMED_OUT = 2,
    LIBUSB_TRANSFER_FREE_BUFFER = 2, LIBUSB_ENDPOINT_IN = 0x80, LIBUSB_ENDPOINT_OUT = 0,
    LIBUSB_REQUEST_TYPE_VENDOR = 0x40, LIBUSB_RECIPIENT_INTERFACE = 1
};

struct libusb_context {};
struct libusb_device { const char *serial; uint8_t bus, port; libusb_context *context = nullptr; };
struct libusb_device_descriptor {
    uint16_t idVendor = 0xcafe, idProduct = 0x4011;
    uint8_t iSerialNumber = 1;
};
struct libusb_device_handle {
    libusb_device *device;
    std::vector<uint8_t> last;
    libusb_context *context;
};
struct libusb_transfer {
    libusb_device_handle *handle;
    uint8_t endpoint;
    uint8_t *buffer;
    int length;
    void (*callback)(libusb_transfer *);
    void *user_data;
    unsigned timeout;
    int status, actual_length;
    uint8_t flags = 0;
};

inline int libusb_init(libusb_context **ctx) { *ctx = new libusb_context; return 0; }
inline void libusb_exit(libusb_context *ctx) { delete ctx; }
inline int libusb_set_option(libusb_context *, int, int) { return 0; }
inline const char *libusb_error_name(int) { return "fixture"; }
inline const char *libusb_strerror(libusb_error) { return "fixture"; }
inline ssize_t libusb_get_device_list(libusb_context *context, libusb_device ***out)
{
    // Deliberately unsorted. Port order must break ties on bus 1.
    static libusb_device a{"A", 2, 1}, b{"B", 1, 5}, c{"C", 1, 2};
    static libusb_device *all[] = {&a, &b, &c, nullptr};
    a.context = b.context = c.context = context;
    *out = all;
    return 3;
}
inline void libusb_free_device_list(libusb_device **, int) {}
inline int libusb_get_device_descriptor(libusb_device *, libusb_device_descriptor *desc)
{
    *desc = {};
    return 0;
}
inline uint8_t libusb_get_bus_number(libusb_device *device) { return device->bus; }
inline int libusb_get_port_numbers(libusb_device *device, uint8_t *ports, int)
{
    ports[0] = device->port;
    return 1;
}
inline int libusb_open(libusb_device *device, libusb_device_handle **handle)
{
    *handle = new libusb_device_handle{device, {}, device->context};
    return 0;
}
inline libusb_device *libusb_get_device(libusb_device_handle *handle) { return handle->device; }
inline int libusb_get_string_descriptor_ascii(libusb_device_handle *handle, uint8_t, uint8_t *out, int length)
{
    const char *serial = handle->device->serial;
    int size = std::min(int(std::strlen(serial)), length);
    std::memcpy(out, serial, size);
    return size;
}
inline void libusb_close(libusb_device_handle *handle) { delete handle; }
inline int libusb_set_auto_detach_kernel_driver(libusb_device_handle *, int) { return 0; }
inline int libusb_attach_kernel_driver(libusb_device_handle *, int) { return 0; }
inline int libusb_kernel_driver_active(libusb_device_handle *, int) { return 0; }
inline int libusb_detach_kernel_driver(libusb_device_handle *, int) { return 0; }
#ifdef USBSID_SID_STREAM
int libusb_claim_interface(libusb_device_handle *, int);
int libusb_release_interface(libusb_device_handle *, int);
#else
inline int libusb_claim_interface(libusb_device_handle *, int) { return 0; }
inline int libusb_release_interface(libusb_device_handle *, int) { return 0; }
#endif
inline int libusb_clear_halt(libusb_device_handle *, uint8_t) { return 0; }

int libusb_control_transfer(libusb_device_handle *, uint8_t, uint8_t, uint16_t, uint16_t,
                            uint8_t *, uint16_t, unsigned);
int libusb_bulk_transfer(libusb_device_handle *, uint8_t, uint8_t *, int, int *, unsigned);
inline uint8_t *libusb_dev_mem_alloc(libusb_device_handle *, size_t size) { return new uint8_t[size]{}; }
inline int libusb_dev_mem_free(libusb_device_handle *, uint8_t *p, size_t) { delete[] p; return 0; }
inline libusb_transfer *libusb_alloc_transfer(int) { return new libusb_transfer{}; }
inline void libusb_free_transfer(libusb_transfer *t)
{
    if (t->flags & LIBUSB_TRANSFER_FREE_BUFFER) std::free(t->buffer);
    delete t;
}
inline void libusb_fill_bulk_transfer(libusb_transfer *t, libusb_device_handle *handle, uint8_t ep,
                                      uint8_t *bytes, int size, void (*callback)(libusb_transfer *),
                                      void *user, unsigned timeout)
{
    *t = {handle, ep, bytes, size, callback, user, timeout, 0, 0};
}
inline int libusb_handle_events_completed(libusb_context *, int *) { return 0; }
#ifdef USBSID_SID_STREAM
int libusb_submit_transfer(libusb_transfer *);
int libusb_handle_events_timeout_completed(libusb_context *, timeval *, int *);
int libusb_cancel_transfer(libusb_transfer *);
#else
inline int libusb_submit_transfer(libusb_transfer *t)
{
    int result = libusb_bulk_transfer(t->handle, t->endpoint, t->buffer, t->length, &t->actual_length, t->timeout);
    if (result == 0) t->callback(t);
    return result;
}
inline int libusb_handle_events_timeout_completed(libusb_context *, timeval *, int *) { return 0; }
inline int libusb_cancel_transfer(libusb_transfer *) { return LIBUSB_ERROR_NOT_FOUND; }
#endif
