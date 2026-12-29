// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 src/builders/residfp-builder/residfp.h,
// residfp-builder.cpp, residfp-emu.{h,cpp} and properties.h, 2026-12-29.
// Copyright 2011-2026 Leandro Nini, 2007-2010 Antti Lankila and 2001 Simon White.
using ReSidFp;
using SidPlayFp.C64;

namespace SidPlayFp;

/// <summary>
/// Builds reSIDfp devices. Each change applies immediately to all attached
/// chips and is remembered for future ones. Continuous controls use [0, 1].
/// </summary>
public sealed class ReSidFpBuilder(string name = "reSIDfp") : SidBuilder(name)
{
    public override SidEngine Engine => SidEngine.ReSidFp;
    public override string Credits =>
        "reSIDfpEmu V3.3.0 Engine:\n" +
        "\t(C) 1999-2002 Simon White\n" +
        "libresidfp V1.3.1:\n" +
        "\t(C) 1999-2002 Dag Lem\n" +
        "\t(C) 2005-2011 Antti S. Lankila\n" +
        "\t(C) 2010-2026 Leandro Nini\n";

    // Distinguish an untouched control from an explicit write of the default.
    // Replaying unrelated setters can restart the running filter integrators.
    private sealed class Setting<T>(T initial, Action<Sid, T> apply) where T : struct
    {
        internal T? Requested { get; set; }
        internal T Value => Requested ?? initial;
        internal void Apply(Sid sid)
        {
            if (Requested is T value) apply(sid, value);
        }
    }

    private readonly Setting<double> curve6581 = new(0.5, static (s, v) => s.FilterCurve6581 = v);
    private readonly Setting<double> curve8580 = new(0.5, static (s, v) => s.FilterCurve8580 = v);
    private readonly Setting<double> range6581 = new(19.0 / 39.0, static (s, v) => s.FilterRange6581 = v);
    private readonly Setting<double> leakage = new(1, static (s, v) => s.DacLeakage = v);
    private readonly Setting<double> offset6581 = new(1, static (s, v) => s.Offset6581 = v);
    private readonly Setting<double> resistance = new(0, static (s, v) => s.DcBlockerResistance = v);
    private readonly Setting<CombinedWaveforms> strength = new(CombinedWaveforms.Average, static (s, v) => s.WaveformStrength = v);
    private readonly Setting<CapsType> caps = new(CapsType.Pf470, static (s, v) => s.Capacitors6581 = v);
    private readonly Setting<int> noise = new(5, static (s, v) => s.NoiseLevel = v);
    private readonly Setting<bool> strongPS = new(false, static (s, v) => s.StrongPulseSaw = v);

    private void Set<T>(Setting<T> setting, T value) where T : struct
    {
        ThrowIfDisposed();
        setting.Requested = value;
        foreach (Device device in Devices)
            setting.Apply(device.Core);
    }

    private static double Unit(double value) => double.IsFinite(value)
        ? Math.Clamp(value, 0, 1)
        : throw new ArgumentOutOfRangeException(nameof(value));

    /// <summary>6581 filter brightness, dark to bright.</summary>
    public double FilterCurve6581 { get => curve6581.Value; set => Set(curve6581, Unit(value)); }

    /// <summary>8580 filter brightness, dark to bright.</summary>
    public double FilterCurve8580 { get => curve8580.Value; set => Set(curve8580, Unit(value)); }

    /// <summary>6581 transconductance, 1 to 40 µA/V². The chip starts at 20 µA/V².</summary>
    public double FilterRange6581 { get => range6581.Value; set => Set(range6581, Unit(value)); }

    /// <summary>Leakage in the oscillator and envelope DACs, none to standard.</summary>
    public double DacLeakage { get => leakage.Value; set => Set(leakage, Unit(value)); }

    /// <summary>6581 waveform offset for volume-register samples, average to loud.</summary>
    public double Offset6581 { get => offset6581.Value; set => Set(offset6581, Unit(value)); }

    /// <summary>DC blocker resistance, 10 kΩ at zero to 1 kΩ at one.</summary>
    public double DcBlockerResistance { get => resistance.Value; set => Set(resistance, Unit(value)); }

    public CombinedWaveforms WaveformStrength
    {
        get => strength.Value;
        set => Set(strength, Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    public CapsType Capacitors6581
    {
        get => caps.Value;
        set => Set(caps, Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>Compatibility shortcut for the 2200 pF (old) and 470 pF capacitors.</summary>
    public void EnableOld6581Caps(bool enable) => Capacitors6581 = enable ? CapsType.Pf2200 : CapsType.Pf470;

    /// <summary>Background noise level, 0 (off) through 8.</summary>
    public int NoiseLevel { get => noise.Value; set => Set(noise, Math.Clamp(value, 0, 8)); }

    /// <summary>
    /// Request a stronger 6581 pulse+saw response. As in libresidfp 1.3.1 a chip
    /// reset clears the switch. Assign it again after loading or resetting a tune
    /// to affect subsequent waveform selections.
    /// </summary>
    public bool StrongPulseSaw { get => strongPS.Value; set => Set(strongPS, value); }

    protected override SidDevice Create(int index, SidChip chip, SidModel model,
        double cpuFrequency, PlaybackOptions options, EventScheduler scheduler)
    {
        var sid = new Sid();
        sid.Write(0x18, 0);

        // ReSIDfpBuilder::create runs before sidbuilder::lock selects the model.
        curve6581.Apply(sid);
        curve8580.Apply(sid);
        range6581.Apply(sid);
        leakage.Apply(sid);
        offset6581.Apply(sid);
        resistance.Apply(sid);
        strength.Apply(sid);
        caps.Apply(sid);
        noise.Apply(sid);
        strongPS.Apply(sid);

        sid.Input(options.DigiBoost && model == SidModel.Mos8580 ? short.MinValue : (short)0);
        sid.Model = model == SidModel.Mos6581 ? ChipModel.Mos6581 : ChipModel.Csg8580;
        // The native builder passes both rates as floats.
        sid.SetSamplingParameters((float)cpuFrequency, options.Sampling, options.SampleRate);
        return new Device(index, chip, model, options, sid);
    }

    private sealed class Device(int index, SidChip chip, SidModel model, PlaybackOptions options, Sid sid)
        : SoftwareSidDevice(index, chip, model, options)
    {
        internal Sid Core { get; } = sid;
        protected override void ResetChip() => Core.Reset();
        protected override byte ReadRegister(byte offset) => Core.Read(offset);
        protected override void WriteRegister(byte offset, byte value) => Core.Write(offset, value);
        protected override int GetOutputCount(int cycles) => Core.GetOutputCount(cycles);
        protected override int Clock(int cycles, Span<short> output) => Core.Clock(cycles, output);
    }
}
