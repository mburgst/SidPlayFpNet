// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SidPlayFp;

// Only the OS USB API crosses the managed boundary. No SID library is loaded.
internal sealed class WinUsbHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public WinUsbHandle() : base(true) { }
    protected override bool ReleaseHandle() => WinUsbNative.WinUsb_Free(handle) != 0;
}

internal static unsafe partial class WinUsbNative
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct OverlappedIo
    {
        internal nuint Internal, InternalHigh;
        internal uint Offset, OffsetHigh;
        internal nint Event;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial int CancelIoEx(nint file, nint overlapped);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_GetOverlappedResult(nint first, nint overlapped, out uint transferred, int wait);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct Setup
    {
        internal byte Type, Request;
        internal ushort Value, Index, Length;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct Interface
    {
        internal byte Length, Type, Number, Alternate, EndpointCount;
        internal byte Class, Subclass, Protocol, StringIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Pipe
    {
        internal int Type;
        internal byte Address;
        internal ushort PacketSize;
        internal byte Interval;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_Initialize(SafeFileHandle file, out WinUsbHandle handle);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_Free(nint handle);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_GetAssociatedInterface(WinUsbHandle first, byte index, out WinUsbHandle other);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_QueryInterfaceSettings(WinUsbHandle handle, byte alternate, out Interface descriptor);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_QueryPipe(WinUsbHandle handle, byte alternate, byte index, out Pipe pipe);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_GetDescriptor(WinUsbHandle handle, byte type, byte index, ushort language,
        byte* buffer, uint size, out uint transferred);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_SetPipePolicy(WinUsbHandle handle, byte address, uint policy, uint size, uint* value);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_ControlTransfer(WinUsbHandle handle, Setup setup, byte* buffer, uint size,
        out uint transferred, nint overlapped);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_WritePipe(WinUsbHandle handle, byte address, byte* buffer, uint size,
        out uint transferred, nint overlapped);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_ReadPipe(WinUsbHandle handle, byte address, byte* buffer, uint size,
        out uint transferred, nint overlapped);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_ResetPipe(WinUsbHandle handle, byte address);
    [LibraryImport("winusb.dll", SetLastError = true)]
    internal static partial int WinUsb_AbortPipe(WinUsbHandle handle, byte address);

    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint CM_Get_Device_Interface_List_SizeW(out uint length, in Guid guid, string? instance, uint flags);
    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint CM_Get_Device_Interface_ListW(in Guid guid, string? instance, char* buffer, uint length, uint flags);
    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint CM_Locate_DevNodeW(out uint node, string instance, uint flags);
    [LibraryImport("cfgmgr32.dll")]
    internal static partial uint CM_Get_DevNode_PropertyW(uint node, in PropertyKey key, out uint type, byte* bytes,
        ref uint length, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        internal Guid Format;
        internal uint Id;
    }
}
