// SPDX-License-Identifier: GPL-3.0-or-later
// C# port, 2026-12-29, of USBSID-Pico-driver in libsidplayfp 3.3.0.
// src/builders/usbsid-builder/driver/src/USBSID{,_Manager}.{h,cpp}
// Copyright (C) 2024-2026 LouD. Distributed without warranty.

using System.ComponentModel;

namespace SidPlayFp;

/// <summary>One CDC connection. Commands and timed packets share the OUT pipe.</summary>
internal sealed partial class UsbSidPort : IDisposable
{
    private const byte Out = 0x02, In = 0x82;
    private static ReadOnlySpan<int> Rates => [1_000_000, 985_248, 1_022_727, 1_023_440, 1_022_730];
    private readonly ISidUsbConnection connection;
    private readonly int timeoutMs;
    private readonly Lock io = new();
    private volatile bool lost;
    private int firmware = -1, features = -1;

    internal UsbSidBoardInfo Info { get; private set; }
    internal int ClockRate { get; private set; }
    internal bool Lost => lost;

    private UsbSidPort(ISidUsbConnection connection, int timeoutMs)
    {
        this.connection = connection;
        this.timeoutMs = timeoutMs;
        worker = new Thread(WritePackets) { IsBackground = true, Name = "USBSID writer" };
    }

    internal static UsbSidPort Open(ISidUsbBus bus, SidUsbDevice device, int timeoutMs)
    {
        var connection = bus.Open(device, 0, 1);
        try
        {
            if (connection.MaxPacketSize(In) < 64 || connection.MaxPacketSize(Out) < 64)
                throw new IOException("USBSID CDC bulk endpoints are missing or too small.");
            var port = new UsbSidPort(connection, timeoutMs);
            port.Initialize(device.Serial);
            port.worker.Start();
            return port;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void Initialize(string serial)
    {
        // ACM DTR + RTS and 9 Mbaud, 8N1. TinyUSB requires the encoding request.
        connection.ControlOut(0x21, 0x22, 3, 0, [], timeoutMs);
        connection.ControlOut(0x21, 0x20, 0, 0, [0x40, 0x54, 0x89, 0, 0, 0, 8], 1000);

        // A previous client may have left a reply on the input pipe.
        Span<byte> junk = stackalloc byte[128];
        for (int i = 0; i < 8; i++)
        {
            try { connection.Read(In, junk, 15); }
            catch (TimeoutException) { break; }
            catch (IOException error) when (!Disconnected(error)) { connection.ResetPipe(In); }
        }

        Command(0xcc); // Mute
        Command(0xd1); // Clear data bus
        Command(0xcd); // Unmute
        int rate = QueryByte(0x57);
        ClockRate = (uint)rate < Rates.Length ? Rates[rate] : 0;
        int count = QueryByte(0x39);
        int fm = QueryByte(0x3a);
        int pcb = QueryByte(0x81, 1);
        int version = FirmwareVersion;
        byte[] config = new byte[12];
        int size = Query([0xd2, 0x37, 0, 0, 0, 0], config);
        if (size != 12 || config[0] != 0x37 || config[1] != 0x7f || config[11] != 0xff)
            config = [];
        if (lost || count > 4 || (count <= 0 && config.Length == 0))
            throw new IOException("No usable SID configuration on USBSID board.");
        Info = new(serial, Math.Max(0, count), fm <= 0 ? -1 : fm, pcb, version, config);
    }

    internal int FirmwareVersion
    {
        get
        {
            if (firmware >= 0) return firmware;
            Span<byte> reply = stackalloc byte[64];
            int length = Query([0xd2, 0x80, 1, 0, 0, 0], reply);
            if (length <= 0) return -1;
            if (length == 1) return firmware = reply[0];

            // Old devices return a length-prefixed dotted version. This
            // format predates batch reads, even if a suffix suggests otherwise.
            int number = 0;
            int end = Math.Min(length, 2 + reply[1]);
            for (int i = 2; i < end; i++)
            {
                if (reply[i] == '.') continue;
                if (reply[i] is < (byte)'0' or > (byte)'9') break;
                number = number * 10 + reply[i] - '0';
                if (number >= 81) return firmware = 0;
            }
            return firmware = number;
        }
    }

    internal int Features => features >= 0 ? features : features = QueryByte(0x82);

    internal void SetClockRate(int hertz, bool suspendSids, bool force)
    {
        int index = Rates.IndexOf(hertz);
        if (index < 0 || (!force && hertz == ClockRate)) return;
        Send([0xd2, 0x50, (byte)index, suspendSids ? (byte)1 : (byte)0, 0, 0]);
        ClockRate = hertz;
    }

    internal void Reset()
    {
        Command(0xce);
        Flush();
    }

    internal void Command(byte command, byte arg = 0) => Send([command, arg, 0]);

    private void Send(ReadOnlySpan<byte> command)
    {
        lock (io)
        {
            try { connection.Write(Out, command, timeoutMs); }
            catch (IOException error)
            {
                if (Disconnected(error)) lost = true;
                throw;
            }
        }
    }

    private int QueryByte(byte subcommand, byte arg = 0)
    {
        Span<byte> reply = stackalloc byte[1];
        return Query([0xd2, subcommand, arg, 0, 0, 0], reply) == 1 ? reply[0] : -1;
    }

    private static bool Disconnected(Exception error) =>
        error.InnerException is Win32Exception { NativeErrorCode: 6 or 433 or 1167 };

    private int Query(ReadOnlySpan<byte> command, Span<byte> reply)
    {
        lock (io)
        {
            try
            {
                connection.Write(Out, command, timeoutMs);
                return connection.Read(In, reply, timeoutMs);
            }
            catch (TimeoutException) { return -1; }
            catch (IOException error)
            {
                if (Disconnected(error)) lost = true;
                else connection.ResetPipe(In);
                return -1;
            }
        }
    }

    internal byte SingleRead(byte register)
    {
        Span<byte> reply = stackalloc byte[1];
        return Query([0x40, register, 0], reply) == 1 ? reply[0] : (byte)0;
    }

    internal int ReadMulti(ReadOnlySpan<byte> registers, Span<byte> values)
    {
        int n = registers.Length;
        if (n is < 1 or > 63 || values.Length < n) return -1;
        Span<byte> command = stackalloc byte[n + 1];
        command[0] = (byte)(0x40 | n);
        registers.CopyTo(command[1..]);
        int received = 0;
        if (FirmwareVersion >= 81)
        {
            received = Query(command, values[..n]);
            if (received < 1) return -1;
        }
        // Fall back to the synchronous command on old firmware and short replies.
        for (int i = received; i < n; i++) values[i] = SingleRead(command[i + 1]);
        return n;
    }
}
