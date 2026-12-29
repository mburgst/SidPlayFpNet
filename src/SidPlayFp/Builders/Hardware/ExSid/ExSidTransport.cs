// SPDX-License-Identifier: GPL-2.0-only
// 2026-12-29: C# port of libexsid 2.1.0 exSID.c, exSID.h and exSID_defs.h
// in libsidplayfp 3.3.0. Copyright 2015-2018, 2021 Thibaut VARENE.

namespace SidPlayFp;

public enum ExSidModel { Standard, Plus }

/// <summary>One exSID USB or exSID+ USB board. Use from a single caller and
/// dispose to reset the SIDs, finish pending output and close the connection.</summary>
public sealed class ExSidTransport : IExSidTransport
{
    private readonly record struct Timing(int WriteCycles, int ReadPre, int ReadPost,
        int ReadOffset, int SelectCycles, int MinDelay, int MaxAdjust, int BufferSize);

    private readonly Timing timing;
    private readonly ISidUsbConnection connection;
    private readonly ExSidFtdi ftdi;
    private readonly ExSidOutput output;
    private long drift;
    private byte lastValue;
    private bool bothSelected, disposed;

    public ExSidModel Model { get; }
    /// <summary>ASCII hardware revision in the high byte, firmware revision in the low byte.</summary>
    public ushort HardwareVersion { get; }
    /// <summary>Threaded output disables physical register reads, as in libexsid.</summary>
    public bool Threaded { get; }

    /// <summary>Open the first available matching device, optionally by exact USB serial.
    /// Standard boards precede Plus boards. Pass threaded=false for blocking SID reads.</summary>
    public static ExSidTransport Open(string? serial = null, bool threaded = true) =>
        Open(SidUsbBus.System, serial, threaded);

    public static ExSidTransport Open(ISidUsbBus bus, string? serial = null, bool threaded = true)
    {
        ArgumentNullException.ThrowIfNull(bus);
        const ushort vendor = 0x0403;
        Exception? lastError = null;
        return Find(0x6001, "exSID USB", ExSidModel.Standard)
            ?? Find(0x6015, "exSID+ USB", ExSidModel.Plus)
            ?? throw new IOException("No matching exSID USB device could be opened.", lastError);

        ExSidTransport? Find(ushort product, string name, ExSidModel model)
        {
            foreach (SidUsbDevice device in bus.Enumerate(vendor, product))
            {
                // These VID/PID pairs are also used by unrelated FTDI UARTs.
                if (device.VendorId != vendor || device.ProductId != product ||
                    device.Product != name || (serial != null && device.Serial != serial))
                    continue;

                ISidUsbConnection usb;
                try { usb = bus.Open(device, 0); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
                {
                    lastError = ex;
                    continue;
                }
                try { return new ExSidTransport(usb, model, threaded); }
                catch
                {
                    usb.Dispose();
                    throw;
                }
            }
            return null;
        }
    }

    private ExSidTransport(ISidUsbConnection usb, ExSidModel model, bool threaded)
    {
        connection = usb;
        Model = model;
        Threaded = threaded;
        // 40 ms buffers rounded down to a multiple of 4096 / 64 * 62.
        timing = model == ExSidModel.Plus
            ? new Timing(3, 2, 2, 0, 2, 2, 4, 23808)
            : new Timing(10, 5, 5, -2, 5, 5, 7, 7936);
        ftdi = new ExSidFtdi(usb);
        ftdi.Write([0xfe, 0xfd]);
        HardwareVersion = (ushort)((ftdi.ReadByte() << 8) | ftdi.ReadByte());
        output = new ExSidOutput(ftdi, timing.BufferSize, model == ExSidModel.Standard, threaded);
    }

    /// <summary>Only the Plus model implements audio routing and muting.</summary>
    public void Audio(ExSidAudio operation)
    {
        Check();
        byte command = operation switch
        {
            ExSidAudio.Mos6581And8580 => 0x5d,
            ExSidAudio.Mos8580And6581 => 0x5e,
            ExSidAudio.Mos8580Both => 0x5f,
            ExSidAudio.Mos6581Both => 0x7d,
            ExSidAudio.Mute => 0x7e,
            ExSidAudio.Unmute => 0x7f,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        if (Model == ExSidModel.Plus) output.Put(command);
    }

    public void SelectChip(ExSidChip chip)
    {
        Check();
        if ((uint)chip > 2) throw new ArgumentOutOfRangeException(nameof(chip));
        drift -= timing.SelectCycles;
        bothSelected = chip == ExSidChip.Both;
        output.Put((byte)(0xbd + (int)chip));
    }

    /// <summary>Only the Plus model implements clock selection.</summary>
    public void SelectClock(ExSidClock clock)
    {
        Check();
        if ((uint)clock > 2) throw new ArgumentOutOfRangeException(nameof(clock));
        if (Model != ExSidModel.Plus) return;
        output.Put((byte)(0x3d + (int)clock), 100);
        drift = 0;
    }

    public void Reset()
    {
        Check();
        output.Put(0xff, 100);
        drift = 0;
    }

    public void Delay(ushort cycles)
    {
        Check();
        drift += cycles;
        SpendDelay(timing.WriteCycles);
    }

    private void SpendDelay(int reserve)
    {
        if (drift <= reserve) return;
        int count = (int)((drift - reserve) / timing.MinDelay);
        output.DelayBytes(count);
        drift -= count * timing.MinDelay;
    }

    private byte Address(byte register, int reserve)
    {
        SpendDelay(reserve);
        drift -= reserve;
        // The firmware offsets the latch within this command. The residual
        // drift remains in the running total for the next command.
        int adjustment = drift < 0 ? 0 : (int)(drift % (timing.MaxAdjust + 1));
        return (byte)(register | (adjustment << 5));
    }

    public void Write(ushort cycles, byte register, byte data)
    {
        Check();
        if (register > 0x18) throw new ArgumentOutOfRangeException(nameof(register));
        drift += cycles;
        output.Put(Address(register, timing.WriteCycles));
        output.Put(data);
        lastValue = data;
    }

    /// <summary>Returns the last bus value in threaded mode. In synchronous mode,
    /// the device must have only one SID selected for a physical read.</summary>
    public byte Read(ushort cycles, byte register)
    {
        TryRead(cycles, register, out byte value);
        return value;
    }

    /// <summary>False in threaded mode, where only the delay is performed.</summary>
    public bool TryRead(ushort cycles, byte register, out byte value)
    {
        Check();
        if (register is < 0x19 or > 0x1c) throw new ArgumentOutOfRangeException(nameof(register));
        if (Threaded)
        {
            Delay(cycles);
            value = lastValue;
            return false;
        }
        if (bothSelected) throw new InvalidOperationException("Select one SID before reading.");
        drift += cycles + timing.ReadOffset;
        byte address = Address(register, timing.ReadPre);
        drift -= timing.ReadPost;
        output.Put(address, 1);
        value = lastValue = ftdi.ReadByte();
        return true;
    }

    /// <summary>Send pending bytes and wait for any active USB write to finish.</summary>
    public void Flush()
    {
        Check();
        output.Flush();
    }

    private void Check()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        output.ThrowIfFailed();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { output.Finish(); }
        finally { connection.Dispose(); }
    }
}
