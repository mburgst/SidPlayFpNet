// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static SidPlayFp.WinUsbNative;

namespace SidPlayFp;

internal sealed unsafe partial class WinUsbConnection : ISidUsbConnection
{
    private sealed class Endpoint(WinUsbHandle owner, int packetSize)
    {
        public readonly WinUsbHandle Owner = owner;
        public readonly int PacketSize = packetSize;
        private int timeout = -1;

        public void SetTimeout(byte address, int ms)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(ms);
            if (timeout == ms) return;
            uint value = (uint)ms;
            Check(WinUsb_SetPipePolicy(Owner, address, 3, sizeof(uint), &value), "set USB transfer timeout");
            timeout = ms;
        }
    }

    private readonly SafeFileHandle file;
    private readonly List<WinUsbHandle> handles = [];
    private readonly Dictionary<byte, Endpoint> pipes = [];
    private readonly Dictionary<byte, WinUsbHandle> interfaces = [];
    private readonly Endpoint control;
    private int closed;

    // Exclusive for playback, shared only for the short read-only descriptor probe.
    internal WinUsbConnection(string path, bool probe)
    {
        const uint readWrite = 0xc0000000, openExisting = 3, overlapped = 0x40000000;
        file = CreateFileW(path, readWrite, probe ? 3u : 0u, 0, openExisting, overlapped, 0);
        if (file.IsInvalid) throw Failure("open USB device");
        try
        {
            Check(WinUsb_Initialize(file, out var first), "initialize WinUSB");
            handles.Add(first);
            control = new Endpoint(first, 0);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    internal SidUsbDevice Describe(string path)
    {
        Span<byte> descriptor = stackalloc byte[18];
        if (Descriptor(1, 0, 0, descriptor) != 18 || descriptor[0] != 18 || descriptor[1] != 1)
            throw new InvalidDataException("Invalid USB device descriptor.");
        ushort vendor = BinaryPrimitives.ReadUInt16LittleEndian(descriptor[8..]);
        ushort product = BinaryPrimitives.ReadUInt16LittleEndian(descriptor[10..]);
        Span<byte> languages = stackalloc byte[256];
        ushort language = 0x0409;
        if ((descriptor[15] | descriptor[16]) != 0 && Descriptor(3, 0, 0, languages) >= 4)
            language = BinaryPrimitives.ReadUInt16LittleEndian(languages[2..]);
        return new SidUsbDevice(path, StringDescriptor(descriptor[16], language),
            StringDescriptor(descriptor[15], language), vendor, product);
    }

    private int Descriptor(byte type, byte index, ushort language, Span<byte> buffer)
    {
        fixed (byte* ptr = buffer)
        {
            Check(WinUsb_GetDescriptor(handles[0], type, index, language, ptr, (uint)buffer.Length,
                out uint actual), "read USB descriptor");
            return (int)actual;
        }
    }

    private string StringDescriptor(byte index, ushort language)
    {
        if (index == 0) return string.Empty;
        Span<byte> data = stackalloc byte[256];
        int length = Descriptor(3, index, language, data);
        if (length < 2 || data[1] != 3 || data[0] < 2 || data[0] > length || (data[0] & 1) != 0)
            throw new InvalidDataException("Invalid USB string descriptor.");
        return Encoding.Unicode.GetString(data[2..data[0]]);
    }

    // Some composite devices group their control and data interfaces in one IAD.
    // The associated-interface index is not the USB bInterfaceNumber.
    internal void Bind(ReadOnlySpan<byte> requested, int firstHandle = 0)
    {
        if (requested.IsEmpty) throw new ArgumentException("Specify at least one USB interface.");
        var missing = new HashSet<byte>(requested.ToArray());
        var current = handles[firstHandle];
        for (int index = 0; ; ++index)
        {
            Check(WinUsb_QueryInterfaceSettings(current, 0, out var descriptor), "read USB interface");
            if (missing.Remove(descriptor.Number))
            {
                interfaces.Add(descriptor.Number, current);
                for (byte i = 0; i < descriptor.EndpointCount; ++i)
                {
                    Check(WinUsb_QueryPipe(current, 0, i, out var pipe), "read USB endpoint");
                    if (pipe.Type != 2 || pipe.PacketSize == 0) continue; // Bulk endpoints only.
                    if (!pipes.TryAdd(pipe.Address, new Endpoint(current, pipe.PacketSize)))
                        throw new InvalidDataException("Duplicate USB endpoint.");
                }
            }
            if (missing.Count == 0) return;
            if (index == byte.MaxValue) throw new IOException("USB interface not present.");
            Check(WinUsb_GetAssociatedInterface(handles[0], (byte)index, out current), "open associated USB interface");
            handles.Add(current);
        }
    }

    private Endpoint PipeAt(byte address)
    {
        ObjectDisposedException.ThrowIf(closed != 0, this);
        return pipes.TryGetValue(address, out var pipe) ? pipe :
            throw new IOException($"USB bulk endpoint 0x{address:X2} is missing.");
    }

    public int MaxPacketSize(byte endpoint) => PipeAt(endpoint).PacketSize;

    public void ControlOut(byte requestType, byte request, ushort value, ushort index, ReadOnlySpan<byte> data, int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(closed != 0, this);
        if ((requestType & 0x80) != 0) throw new ArgumentOutOfRangeException(nameof(requestType));
        var setup = new Setup { Type = requestType, Request = request, Value = value, Index = index,
            Length = checked((ushort)data.Length) };
        var recipient = Recipient(requestType, index);
        control.SetTimeout(0, timeoutMs);
        fixed (byte* ptr = data)
        {
            Check(WinUsb_ControlTransfer(recipient, setup, ptr, setup.Length, out uint n, 0), "send USB control request");
            CheckLength(data.Length, n);
        }
    }

    private WinUsbHandle Recipient(byte type, ushort index) => (type & 0x1f) switch
    {
        0 => control.Owner,
        1 when interfaces.TryGetValue((byte)index, out var handle) => handle,
        2 => PipeAt((byte)index).Owner,
        _ => throw new IOException("Unknown USB request recipient.")
    };

    public void Write(byte endpoint, ReadOnlySpan<byte> data, int timeoutMs)
    {
        if ((endpoint & 0x80) != 0) throw new ArgumentOutOfRangeException(nameof(endpoint));
        var pipe = PipeAt(endpoint);
        pipe.SetTimeout(endpoint, timeoutMs);
        fixed (byte* ptr = data)
        {
            Check(WinUsb_WritePipe(pipe.Owner, endpoint, ptr, (uint)data.Length, out uint n, 0), "write USB data");
            // Never replay part of a timed SID packet on a short transfer.
            CheckLength(data.Length, n);
        }
    }

    public int Read(byte endpoint, Span<byte> data, int timeoutMs)
    {
        if ((endpoint & 0x80) == 0) throw new ArgumentOutOfRangeException(nameof(endpoint));
        var pipe = PipeAt(endpoint);
        pipe.SetTimeout(endpoint, timeoutMs);
        fixed (byte* ptr = data)
        {
            Check(WinUsb_ReadPipe(pipe.Owner, endpoint, ptr, (uint)data.Length, out uint n, 0), "read USB data");
            if (n > data.Length) throw new IOException("USB read exceeded the supplied buffer.");
            return (int)n;
        }
    }

    public void ResetPipe(byte endpoint) =>
        Check(WinUsb_ResetPipe(PipeAt(endpoint).Owner, endpoint), "reset USB pipe");

    public void AbortPipe(byte endpoint) =>
        Check(WinUsb_AbortPipe(PipeAt(endpoint).Owner, endpoint), "abort USB transfer");

    internal static void CheckLength(int requested, uint actual)
    {
        if (actual != requested) throw new IOException($"USB sent {actual} of {requested} bytes.");
    }

    private static void Check(int result, string operation)
    {
        if (result == 0) throw Failure(operation);
    }

    private static Exception Failure(string operation) => Failure(operation, Marshal.GetLastPInvokeError());

    internal static Exception Failure(string operation, int code)
    {
        var cause = new Win32Exception(code);
        string message = $"Cannot {operation}: {cause.Message} ({code}).";
        return code is 121 or 1460 ? new TimeoutException(message, cause) : new IOException(message, cause);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        for (int i = handles.Count - 1; i >= 0; --i) handles[i].Dispose();
        if (shared)
        {
            control.Owner.DangerousRelease();
            file.DangerousRelease();
        }
        else file.Dispose();
    }
}
