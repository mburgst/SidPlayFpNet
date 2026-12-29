// SPDX-License-Identifier: GPL-2.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using SidPlayFp;

namespace Checks;

internal static class SystemUsbChecks
{
    internal static void Run()
    {
        if (!SidUsbBus.Matches("vid_0403&pid_6015", 0x403, 0x6015) ||
            !SidUsbBus.Matches("VID_CAFE&PID_4011&MI_00", 0xcafe, 0x4011) ||
            SidUsbBus.Matches("VID_CAFE&PID_4011&MI_01", 0xcafe, 0x4011) ||
            SidUsbBus.Matches("VID_CAFE&PID_40110", 0xcafe, 0x4011) ||
            SidUsbBus.LocationOrder.Compare("USBROOT(0)#USB(10)", "USBROOT(0)#USB(2)") <= 0)
            throw new InvalidOperationException("USB interface matching or physical order changed.");

        SidUsbDevice expected = new("A", "B", "exSID USB", 0x0403, 0x6001);
        SidUsbBus.Verify(expected, expected);
        Throws<IOException>(() => SidUsbBus.Verify(expected, expected with { Product = "Other FTDI device" }));
        Throws<IOException>(() => SidUsbBus.Verify(expected, expected with { Serial = "C" }));
        Throws<IOException>(() => WinUsbConnection.CheckLength(64, 63));
        if (WinUsbConnection.Failure("read", 121) is not TimeoutException ||
            WinUsbConnection.Failure("write", 1167) is not IOException { InnerException: Win32Exception { NativeErrorCode: 1167 } })
            throw new InvalidOperationException("Wrong USB error classification.");

        // Parameterless constructors must not open the bus, even on a machine without WinUSB.
        using var ex = new ExSidBuilder();
        using var us = new UsbSidBuilder();
        if (ex.UsedDevices != 0 || us.UsedDevices != 0)
            throw new InvalidOperationException("A hardware builder eagerly claimed devices.");
    }

    // Only the explicit --winusb-test run redirects the WinUSB imports.
    // The OS file handle is a temporary disk file, never a device path.
    internal static void WinUsb(string fixture)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        nint library = NativeLibrary.Load(Path.GetFullPath(fixture));
        NativeLibrary.SetDllImportResolver(typeof(WinUsbConnection).Assembly,
            (name, _, _) => name == "winusb.dll" ? library : 0);

        string path = Path.GetTempFileName();
        try
        {
            for (int i = 0; i < 2; ++i)
            {
                using var usb = new WinUsbConnection(path, probe: false);
                SidUsbBus.Verify(new SidUsbDevice(path, "B2", "Pico", 0xcafe, 0x4011), usb.Describe(path));
                usb.Bind([0, 1]);
                if (usb.MaxPacketSize(2) != 64 || usb.MaxPacketSize(0x82) != 64)
                    throw new InvalidOperationException("Invalid bulk endpoints.");
                Throws<IOException>(() => usb.MaxPacketSize(0x81));
                usb.ControlOut(0x21, 0x22, 3, 0, [], 0);
                usb.ControlOut(0x21, 0x20, 0, 0, [0x40, 0x54, 0x89, 0, 0, 0, 8], 1000);
                usb.ControlOut(0x40, 3, 0x8123, 0x1201, [], 500);
                byte[] packet = [0x84, 0x18, 0x0f, 0xfe, 0xdb];
                usb.Write(2, packet, 0);
                Throws<IOException>(() => usb.Write(2, packet, 0));
                var buffer = new byte[64];
                Throws<TimeoutException>(() => usb.Read(0x82, buffer, 15));
                if (usb.Read(0x82, buffer, 1000) != 2 || buffer[0] != 0x37 || buffer[1] != 0x7f)
                    throw new InvalidOperationException("Bad short read.");
                usb.ResetPipe(0x82);
                usb.AbortPipe(2);
                var error = Throws<IOException>(() => usb.Read(0x82, buffer, 1000));
                if (error.InnerException is not Win32Exception { NativeErrorCode: 1167 })
                    throw new InvalidOperationException("Lost the OS disconnect error.", error);
                using (var stream = usb.OpenInterface(7))
                {
                    if (stream.ControlIn(0xc1, 0x12, 0, 7, buffer.AsSpan(0, 16), 1000) != 16 || buffer[10] != 0x7f)
                        throw new InvalidOperationException("Bad stream descriptor.");
                    var packets = Enumerable.Range(0, 4).Select(_ => new byte[64]).ToArray();
                    var reads = packets.Select(p => stream.ReadAsync(0x87, p).AsTask()).ToArray();
                    if (!Task.WaitAll(reads, TimeSpan.FromSeconds(5))) throw new TimeoutException("Stream fixture.");
                    for (int j = 0; j < reads.Length; ++j)
                        if (reads[j].Result != 63 || packets[j][2] != 15 + j || packets[j][48] != 0x80)
                            throw new InvalidOperationException("Asynchronous stream reply.");
                    Throws<OperationCanceledException>(() => stream.ReadAsync(0x87, buffer, new CancellationToken(true)));
                }
                usb.Dispose();
                Throws<ObjectDisposedException>(() => usb.Read(0x82, buffer, 10));
            }
        }
        finally { File.Delete(path); }
        Console.WriteLine("WinUSB ABI fixture passed twice, including timeouts, disconnect and reopen.");
    }

    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
