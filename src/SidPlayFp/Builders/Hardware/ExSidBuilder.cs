// SPDX-License-Identifier: GPL-2.0-only
// C# port, 2026-12-29, of libsidplayfp 3.3.0 src/builders/exsid-builder/
// exsid.h, exsid-builder.cpp and exsid-emu.{h,cpp}.
// Copyright 2015-2017, 2021 Thibaut VARENE.
// Based on HardSID code by Simon White (2000-2002) and Jarno Paananen (2001-2002).

using SidPlayFp.C64;

namespace SidPlayFp;

// Numeric values follow the exSID transport API.
public enum ExSidAudio { Mos6581And8580, Mos8580And6581, Mos8580Both, Mos6581Both, Mute, Unmute }
public enum ExSidClock { Pal, Ntsc, OneMHz }
public enum ExSidChip { Mos6581, Mos8580, Both }

/// <summary>
/// An already opened exSID connection. Each
/// delay, write or read advances the board by the supplied number of cycles.
/// Dispose closes the connection. No native driver is part of the library.
/// </summary>
public interface IExSidTransport : IDisposable
{
    void Audio(ExSidAudio operation);
    void SelectChip(ExSidChip chip);
    void SelectClock(ExSidClock clock);
    void Reset();
    void Delay(ushort cycles);
    void Write(ushort cycles, byte register, byte data);
    byte Read(ushort cycles, byte register);
}

/// <summary>
/// Forwards C64 bus activity to one opened transport per emulated SID.
/// Hardware produces the sound. This builder returns no PCM samples.
/// </summary>
public sealed class ExSidBuilder : SidBuilder
{
    private readonly Func<IExSidTransport> open;

    /// <summary>Open the first available exSID lazily, with the threaded driver.</summary>
    public ExSidBuilder() : this(() => ExSidTransport.Open()) { }

    /// <param name="open">Opens a new, independently disposable connection on demand.</param>
    /// <param name="name">Name used in player diagnostics.</param>
    public ExSidBuilder(Func<IExSidTransport> open, string name = "exSID") : base(name) =>
        this.open = open ?? throw new ArgumentNullException(nameof(open));

    public override SidEngine Engine => SidEngine.ExSid;
    public override string Credits => "exSID V3.3.0 Engine:\n\t(C) 2015-2017,2021 Thibaut VARENE\n";

    // Upstream exSID::flush() does nothing. Clock advancement happens in Device.Flush.
    public void Flush() => ThrowIfDisposed();

    protected override SidDevice Create(int index, SidChip chip, SidModel model, double cpuFrequency,
                                        PlaybackOptions options, EventScheduler scheduler)
    {
        var port = open() ?? throw new InvalidOperationException("exSID ERROR: unable to open device");
        try
        {
            bool newer = model == SidModel.Mos8580;
            port.Audio(newer ? ExSidAudio.Mos8580Both : ExSidAudio.Mos6581Both);
            port.SelectChip(newer ? ExSidChip.Mos8580 : ExSidChip.Mos6581);
            port.Audio(ExSidAudio.Mute);
            port.SelectClock((float)cpuFrequency < 1_000_000f ? ExSidClock.Pal : ExSidClock.Ntsc);
            port.Audio(ExSidAudio.Unmute);
            return new Device(index, chip, model, options, port);
        }
        catch
        {
            port.Dispose();
            throw;
        }
    }

    private sealed class Device(int index, SidChip chip, SidModel model, PlaybackOptions options, IExSidTransport port)
        : SidDevice(index, chip, model, options)
    {
        private long accessTime;
        private byte bus;
        private bool hasRead;

        protected override void ResetCore(byte volume)
        {
            port.Reset();
            port.Write(0, 0x18, volume);
            accessTime = 0;
            hasRead = false;
        }

        private ushort Delay(long time)
        {
            long cycles = time - accessTime;
            accessTime = time;
            while (cycles > ushort.MaxValue)
            {
                port.Delay(ushort.MaxValue);
                cycles -= ushort.MaxValue;
            }
            return checked((ushort)cycles);
        }

        protected internal override void Flush(long time)
        {
            ushort remaining = Delay(time);
            if (remaining != 0) port.Delay(remaining);
        }

        protected override byte ReadCore(long time, byte offset)
        {
            if (offset is < 0x19 or > 0x1c) return bus;
            if (!hasRead)
            {
                hasRead = true;
                // The first valid read can be a model probe. In that case
                // the physical bus and its pending cycle delta stay untouched.
                if (offset == 0x1b) return Model == SidModel.Mos8580 ? (byte)2 : (byte)3;
            }
            ushort cycles = Delay(time);
            // In threaded mode clkdread accounts for time but leaves busValue unchanged.
            if (port is ExSidTransport { Threaded: true })
            {
                port.Delay(cycles);
                return bus;
            }
            return bus = port.Read(cycles, offset);
        }

        protected override void WriteCore(long time, byte offset, byte value)
        {
            bus = value;
            if (offset <= 0x18) port.Write(Delay(time), offset, value);
        }

        protected override void Release()
        {
            try { port.Audio(ExSidAudio.Mute); }
            finally { port.Dispose(); }
        }
    }
}
