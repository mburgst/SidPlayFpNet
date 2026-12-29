// SPDX-License-Identifier: GPL-2.0-or-later
// ABI fixture only. No calls to WinUSB and no access to a physical device.
// Build with gcc -std=c11 -O2 -Wall -shared tools/winusb-test.c -o artifacts/winusb-test.dll
#include <windows.h>
#include <winusb.h>
#include <string.h>

#define TEST __declspec(dllexport) BOOL WINAPI
#define CHECK(condition) do { if (!(condition)) { SetLastError(ERROR_INVALID_DATA); return FALSE; } } while(0)
static int handles, step;
static unsigned char control, data, stream;
static ULONG timeout[256];

TEST WinUsb_Initialize(HANDLE file, PWINUSB_INTERFACE_HANDLE out)
{
    CHECK(GetFileType(file) == FILE_TYPE_DISK && !handles);
    *out = &control;
    handles = 1;
    step = 0;
    memset(timeout, 0xff, sizeof timeout);
    return TRUE;
}

TEST WinUsb_GetDescriptor(WINUSB_INTERFACE_HANDLE h, UCHAR type, UCHAR index, USHORT lang,
                          PUCHAR buffer, ULONG length, PULONG actual)
{
    static const BYTE device[] = {18,1,0,2,0,0,0,64,0xfe,0xca,0x11,0x40,0,1,0,1,2,1};
    static const BYTE languages[] = {4,3,7,4};
    static const BYTE product[] = {10,3,'P',0,'i',0,'c',0,'o',0};
    static const BYTE serial[] = {6,3,'B',0,'2',0};
    CHECK(h == &control && type == (step ? 3 : 1));
    const BYTE *p = step == 0 ? device : step == 1 ? languages : step == 2 ? serial : product;
    CHECK(index == (step <= 1 ? 0 : step == 2 ? 2 : 1) && lang == (step <= 1 ? 0 : 0x407));
    CHECK(length >= p[0]);
    memcpy(buffer,p,p[0]);
    *actual = p[0];
    step++;
    return TRUE;
}

TEST WinUsb_GetAssociatedInterface(WINUSB_INTERFACE_HANDLE h, UCHAR index, PWINUSB_INTERFACE_HANDLE out)
{
    if (index == 1) {
        CHECK(h == &control && handles == 2 && step == 14);
        *out = &stream;
        handles++;
        return TRUE;
    }
    CHECK(h == &control && handles == 1 && index == 0);
    *out = &data;
    handles++;
    return TRUE;
}

TEST WinUsb_QueryInterfaceSettings(WINUSB_INTERFACE_HANDLE h, UCHAR alt, PUSB_INTERFACE_DESCRIPTOR d)
{
    CHECK(alt == 0 && (step == 4 || (step == 14 && h == &stream)));
    memset(d,0,sizeof *d);
    d->bInterfaceNumber = h == &stream ? 7 : h == &data;
    d->bNumEndpoints = h == &data ? 2 : 1;
    return TRUE;
}

TEST WinUsb_QueryPipe(WINUSB_INTERFACE_HANDLE h, UCHAR alt, UCHAR n, PWINUSB_PIPE_INFORMATION pipe)
{
    CHECK(alt == 0 && n < 2);
    pipe->PipeType = h == &data ? UsbdPipeTypeBulk : UsbdPipeTypeInterrupt;
    pipe->PipeId = h == &data ? (n ? 0x82 : 2) : 0x81;
    pipe->MaximumPacketSize = 64;
    pipe->Interval = 0xff;
    if (h == &stream) { pipe->PipeType = UsbdPipeTypeBulk; pipe->PipeId = 0x87; }
    return TRUE;
}

TEST WinUsb_SetPipePolicy(WINUSB_INTERFACE_HANDLE h, UCHAR ep, ULONG policy, ULONG size, PVOID value)
{
    CHECK(h == (ep == 0x87 ? &stream : ep ? &data : &control) && policy == 3 && size == 4);
    timeout[ep] = *(ULONG *)value;
    return TRUE;
}

TEST WinUsb_ControlTransfer(WINUSB_INTERFACE_HANDLE h, WINUSB_SETUP_PACKET s, PUCHAR buf,
                            ULONG size, PULONG done, LPOVERLAPPED ov)
{
    if (h == &stream) {
        CHECK(s.RequestType == 0xc1 && s.Request == 0x12 && s.Index == 7 && s.Value == 0);
        CHECK(s.Length == 16 && size == 16 && timeout[0] == 1000 && step++ == 14);
        memset(buf, 0, size);
        buf[10] = 0x7f;
        *done = 16;
        return TRUE;
    }
    CHECK(!ov && h == &control && s.Length == size);
    if (step == 4) {
        CHECK(timeout[0] == 0 && s.RequestType == 0x21 && s.Request == 0x22 && s.Value == 3 && !s.Index && !size);
    } else if (step == 5) {
        const BYTE line[7] = {0x40,0x54,0x89,0,0,0,8};
        CHECK(timeout[0] == 1000 && s.RequestType == 0x21 && s.Request == 0x20 && s.Value == 0 && !s.Index);
        CHECK(size == sizeof line && !memcmp(buf,line,sizeof line));
    } else {
        CHECK(step == 6 && timeout[0] == 500 && s.RequestType == 0x40 && s.Request == 3);
        CHECK(s.Value == 0x8123 && s.Index == 0x1201 && !size);
    }
    *done = size;
    step++;
    return TRUE;
}

TEST WinUsb_WritePipe(WINUSB_INTERFACE_HANDLE h, UCHAR ep, PUCHAR buf, ULONG size, PULONG done, LPOVERLAPPED ov)
{
    CHECK(!ov && h == &data && ep == 2 && timeout[ep] == 0);
    CHECK(size == 5 && !memcmp(buf,"\x84\x18\x0f\xfe\xdb",5));
    CHECK(step == 7 || step == 8);
    *done = step++ == 7 ? size : size - 1;
    return TRUE;
}

TEST WinUsb_ReadPipe(WINUSB_INTERFACE_HANDLE h, UCHAR ep, PUCHAR buf, ULONG size, PULONG done, LPOVERLAPPED ov)
{
    if (h == &stream) {
        CHECK(ov && ov->hEvent && size == 64 && ep == 0x87 && timeout[ep] == 0);
        memset(buf, 0, size);
        buf[0] = 0x53;
        buf[2] = step++;
        buf[48] = 0x80;
        ov->InternalHigh = 63;
        SetEvent(ov->hEvent);
        SetLastError(ERROR_IO_PENDING);
        return FALSE;
    }
    CHECK(!ov && h == &data && ep == 0x82 && size == 64);
    switch (step++) {
    case 9:
        CHECK(timeout[ep] == 15);
        SetLastError(ERROR_SEM_TIMEOUT);
        return FALSE;
    case 10:
        CHECK(timeout[ep] == 1000);
        *done = 2;
        buf[0] = 0x37;
        buf[1] = 0x7f;
        return TRUE;
    default:
        CHECK(step == 14);
        SetLastError(ERROR_DEVICE_NOT_CONNECTED);
        return FALSE;
    }
}

TEST WinUsb_ResetPipe(WINUSB_INTERFACE_HANDLE h, UCHAR ep)
{
    CHECK(h == &data && ep == 0x82 && step++ == 11);
    return TRUE;
}

TEST WinUsb_AbortPipe(WINUSB_INTERFACE_HANDLE h, UCHAR ep)
{
    CHECK(h == &data && ep == 2 && step++ == 12);
    return TRUE;
}

TEST WinUsb_GetOverlappedResult(WINUSB_INTERFACE_HANDLE h, LPOVERLAPPED ov, PULONG n, BOOL wait)
{
    CHECK(h == &control && ov && ov->hEvent && !wait);
    *n = (ULONG)ov->InternalHigh;
    return TRUE;
}

TEST WinUsb_Free(WINUSB_INTERFACE_HANDLE h)
{
    CHECK(h == (handles == 3 ? &stream : handles == 2 ? &data : &control));
    handles--;
    return TRUE;
}
