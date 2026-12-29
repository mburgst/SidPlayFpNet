// SPDX-License-Identifier: GPL-2.0-only
// 2026-12-29: C# adaptation of libexsid 2.1.0 exSID_ftdiwrap.c/.h,
// exSID_defs.h and exSID.c. Copyright 2015-2018, 2021 Thibaut VARENE.

namespace SidPlayFp;

/// <summary>Single-channel FTDI UART configuration and framing over raw USB.</summary>
internal sealed class ExSidFtdi
{
    private const byte In = 0x81, Out = 0x02;
    private const int TimeoutMs = 5000;
    private readonly ISidUsbConnection usb;
    private const int PacketSize = 64, TransferSize = 4096;
    private readonly byte[] packet = new byte[TransferSize];
    private int index, length;

    internal ExSidFtdi(ISidUsbConnection connection)
    {
        usb = connection;
        if (usb.MaxPacketSize(In) != PacketSize || usb.MaxPacketSize(Out) != PacketSize)
            throw new IOException("Unexpected exSID FTDI bulk endpoints.");

        // FTDI SIO interface A uses index 1. SET_BAUD_RATE carries the upper
        // divisor bits instead, with divisor 1 reserved for 2,000,000 baud.
        Set(0, 0);          // Reset device
        Set(3, 0x4138, 0);  // libftdi initializes 9600 baud on open, divisor 312.5
        Set(3, 1, 0);       // 2 Mbaud
        Set(4, 8);          // 8 data bits, no parity, 1 stop bit
        Set(2, 0);          // No software or hardware flow control
        Set(9, 1);          // 1 ms latency

        void Set(byte request, ushort value, ushort channel = 1) =>
            usb.ControlOut(0x40, request, value, channel, [], TimeoutMs);
    }

    internal void Write(ReadOnlySpan<byte> bytes)
    {
        // libftdi's default bulk request size is independent of the larger
        // libexsid buffers and of the 64-byte USB full-speed packet size.
        while (!bytes.IsEmpty)
        {
            int length = Math.Min(TransferSize, bytes.Length);
            usb.Write(Out, bytes[..length], TimeoutMs);
            bytes = bytes[length..];
        }
    }

    internal byte ReadByte()
    {
        // Each packet within one FTDI transfer has its own two status bytes.
        long start = Environment.TickCount64;
        while (index >= length)
        {
            long remaining = TimeoutMs - (Environment.TickCount64 - start);
            if (remaining <= 0) throw new TimeoutException("Timed out waiting for exSID data.");
            int count = usb.Read(In, packet, (int)remaining);
            if ((uint)count > packet.Length || count % PacketSize == 1)
                throw new IOException("Invalid FTDI status packet.");
            index = length = 0;
            for (int offset = 0; offset < count; offset += PacketSize)
            {
                int size = Math.Min(PacketSize, count - offset) - 2;
                packet.AsSpan(offset + 2, size).CopyTo(packet.AsSpan(length));
                length += size;
            }
        }
        return packet[index++];
    }
}
