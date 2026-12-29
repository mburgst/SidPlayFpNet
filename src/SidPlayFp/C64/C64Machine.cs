// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 c64/c64.cpp, c64.h and player.cpp, 2026-12-29.
// Copyright 2011-2025 Leandro Nini, 2007-2010 Antti Lankila and 2000-2001 Simon White.

namespace SidPlayFp.C64;

internal sealed partial class C64Machine : ICpuBus
{
    private readonly EventScheduler scheduler = new();
    private readonly Mos6510 cpu;
    private readonly Mos652x cia1, cia2;
    private readonly Mos656x vic;
    private int irqCount;
    private bool busAvailable = true;

    internal SidDevice[] Chips { get; private set; } = [];
    internal OplDevice? Opl { get; private set; }
    private long oplAccessTime;
    private SidBuilder? builder;
    private ReSidFpBuilder? defaultFp;
    private SidLiteBuilder? defaultLite;
    internal SidBuilder? Builder => builder;
    private uint startTime, random = Seed((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    internal ushort TimerA => cia1.LastTimerA;
    internal long Time => scheduler.GetTime(Phase.Phi1);
    private uint Milliseconds => (uint)(long)(Time * 1000 / Frequency);
    internal uint TimeMs => unchecked(Milliseconds - startTime);
    internal C64Model Model { get; private set; }
    internal double Frequency { get; private set; } = 4433618.75 * 4 / 18;
    internal ushort DriverAddress { get; private set; }
    internal ushort DriverLength { get; private set; }
    internal int PowerOnDelay { get; private set; }
    internal void Debug(TextWriter? output) => cpu.Debug(output);

    internal C64Machine()
    {
        cpu = new Mos6510(scheduler, this);
        vic = new Mos656x(scheduler, Interrupt, SetBa);
        cia1 = new Mos652x(scheduler, Interrupt, high => vic.Lightpen(!high));
        cia2 = new Mos652x(scheduler, asserted => { if (asserted) cpu.TriggerNmi(); });
        InitKernal();
    }

    internal C64Machine(SidTune tune, int song, PlaybackOptions options) : this() =>
        Load(tune, song, options);

    internal void Load(SidTune tune, int song, PlaybackOptions options)
    {
        Release();
        try
        {
            Configure(tune, options);
            Reset(tune, song, options);
        }
        catch
        {
            Release();
            throw;
        }
    }

    internal void Release()
    {
        if (Opl != null) oplAccessTime = Opl.AccessTime;
        Opl = null;
        Array.Clear(sidMap);
        var oldBuilder = builder;
        var devices = Chips;
        Chips = [];
        builder = null;
        oldBuilder?.UnlockAll(devices);
    }

    private void Configure(SidTune tune, PlaybackOptions options)
    {
        if (tune.C64Data.Length + tune.LoadAddress > 65536)
            throw new InvalidDataException("SIDPLAYER ERROR: Size of music data exceeds C64 memory.");
        if (tune.Compatibility == SidCompatibility.Basic && options.BasicRom.IsEmpty)
            throw new InvalidOperationException("BASIC playback requires a BASIC ROM.");
        if (tune.FmOpl || options.ForceOpl) Opl = new OplDevice(options, Frequency, oplAccessTime);

        Model = options.ForceC64Model ? options.DefaultC64Model : tune.Clock switch
        {
            SidClock.Pal => C64Model.Pal,
            SidClock.Ntsc => C64Model.Ntsc,
            _ => options.DefaultC64Model
        };
        (Frequency, int power, VicModel videoChip) = Model switch
        {
            C64Model.Pal => (4433618.75 * 4 / 18, 50, VicModel.Mos6569),
            C64Model.Ntsc => (3579545.455 * 4 / 14, 60, VicModel.Mos6567R8),
            C64Model.OldNtsc => (3579545.455 * 4 / 14, 60, VicModel.Mos6567R56A),
            C64Model.Drean => (3582056.25 * 4 / 14, 50, VicModel.Mos6572),
            _ => (3575611.49 * 4 / 14, 50, VicModel.Mos6573)
        };
        vic.SetModel(videoChip);
        cia1.SetDayOfTimeRate((int)(Frequency / power));
        cia2.SetDayOfTimeRate((int)(Frequency / power));
        cia1.SetModel(options.CiaModel);
        cia2.SetModel(options.CiaModel);
        builder = options.Builder ?? options.Engine switch
        {
            SidEngine.ReSidFp => defaultFp ??= new ReSidFpBuilder(),
            SidEngine.SidLite => defaultLite ??= new SidLiteBuilder(),
            SidEngine.None => null,
            _ => throw new ArgumentException("External SID playback requires a builder.")
        };
        if (builder is null) return;
        var addresses = tune.Chips.Select(chip => chip.Address).ToList();
        if (tune.Chips.Count < 2 && options.SecondSidAddress != 0) addresses.Add(options.SecondSidAddress);
        if (tune.Chips.Count < 3 && options.ThirdSidAddress != 0) addresses.Add(options.ThirdSidAddress);
        var devices = new List<SidDevice>(addresses.Count);
        try
        {
            for (int i = 0; i < addresses.Count; ++i)
            {
                ushort address = addresses[i];
                if (address is not (>= 0xd400 and <= 0xd7ff or >= 0xde00 and <= 0xdfff))
                    throw new InvalidDataException("SIDPLAYER ERROR: Unsupported SID address.");
                SidChip chip = i < tune.Chips.Count ? tune.Chips[i] : new(address, SidModel.Unknown, SidPan.Center);
                SidModel model = chip.Model;
                if (options.ForceSidModel || model is SidModel.Any or SidModel.Unknown)
                    model = i == 0 ? options.DefaultSidModel : devices[0].Model;
                devices.Add(builder.Lock(i, chip, model, Frequency, options, scheduler));
            }
        }
        finally { Chips = devices.ToArray(); } // Release also covers partial hardware allocation.
    }

    // sidrandom.h seeds from seconds, then advances once per random power-on.
    private static uint Seed(uint seed) => unchecked(seed * 1103515245 + 12345);
    internal void SetPowerOnSeed(uint value) => random = Seed(value);

    internal void Reset(SidTune tune, int song, PlaybackOptions options)
    {
        scheduler.Reset();
        cia1.Reset();
        cia2.Reset();
        vic.Reset();
        foreach (SidDevice chip in Chips) chip.Reset();
        InitMemory(options);
        irqCount = 0;
        busAvailable = true;
        // Power-on advances peripherals and analog state before releasing the CPU.
        int delay = options.PowerOnDelay;
        if (delay > PlaybackOptions.MaxPowerOnDelay)
        {
            random = unchecked(random * 13 + 1);
            delay = (int)(random >> 3) & PlaybackOptions.MaxPowerOnDelay;
        }
        PowerOnDelay = 8000 + delay;
        for (int i = 0; i < PowerOnDelay; i++)
        {
            scheduler.Clock();
            scheduler.Clock();
            scheduler.Clock();
            foreach (SidDevice chip in Chips)
            {
                chip.Flush(Time);
                chip.BeginBlock();
            }
            Opl?.Flush(Time);
            Opl?.BeginBlock();
        }
        byte video = Model is C64Model.Pal or C64Model.Drean ? (byte)1 : (byte)0;
        DriverAddress = PsidDriver.Install(tune, song, options.ZeroXY, video, ram, kernal, basic, out ushort length);
        DriverLength = length;
        cpu.Reset();
        startTime = Milliseconds;
    }

    private void Interrupt(bool asserted)
    {
        if (asserted)
        {
            if (irqCount++ == 0) cpu.TriggerIrq();
        }
        else if (--irqCount == 0) cpu.ClearIrq();
    }

    private void SetBa(bool available)
    {
        if (available == busAvailable) return;
        busAvailable = available;
        cpu.SetRdy(available);
    }

    internal int Play(int events)
    {
        foreach (var chip in Chips) chip.BeginBlock();
        Opl?.BeginBlock();
        for (int i = 0; i < events;) i += scheduler.Clock(events - i);
        foreach (var chip in Chips) chip.Flush(Time);
        Opl?.Flush(Time);
        return Chips.Length == 0 ? 0 : Chips[^1].Count;
    }
}
