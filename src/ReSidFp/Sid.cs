// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 1999, 2004 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# audio path from libresidfp 1.3.1 src/SID.{h,cpp},
// Voice.h, residfp/residfp_defs.h and residfp/residfp.{h,cpp}.

namespace ReSidFp;

public enum CapsType { Pf2200, Pf470, Pf330 }

/// <summary>
/// One audio-capable SID. Configure the clock and output rate before calling Clock.
/// Register offsets are relative to the SID base. Use one instance per chip.
/// </summary>
public sealed partial class Sid
{
    public const string UpstreamVersion = "1.3.1";
    private DigitalSid digital = new();
    private Filter6581 filter6581 = new();
    private Filter8580 filter8580 = new();
    private ExternalFilter external = new();
    private OutputStage output = new();
    private float[] oscillatorDac = new float[4096];
    private float[] envelopeDac = new float[256];
    private Filter filter;
    private Resampler? resampler;
    private double frequency;
    private double samplingFrequency;
    private SamplingMethod method;
    private int scale;
    private Tuning tuning = new();

    // Keep user-facing values together so a restore never replays setters.
    // Some setters restart integrators and would discard the saved voltages.
    private struct Tuning()
    {
        internal double Leakage = 1.0, Offset = 1.0, Resistance;
        internal double Curve6581 = 0.5, Curve8580 = 0.5, Range6581 = 19.0 / 39.0;
        internal int Noise = 5;
        internal CapsType Caps = CapsType.Pf470;
        internal bool Enabled = true;
    }

    public Sid(ChipModel model = ChipModel.Csg8580)
    {
        filter = filter8580;
        // The native constructor powers on as an 8580 before any model selection.
        if (model == ChipModel.Mos6581) filter8580.Restart();
        Model = model;
        Reset();
    }

    /// <summary>Changing the model restarts its filter integrators, not the oscillators.</summary>
    public ChipModel Model
    {
        get => digital.Model;
        set
        {
            digital.Model = value;
            filter = value == ChipModel.Mos6581 ? filter6581 : filter8580;
            scale = value == ChipModel.Mos6581 ? 3 : 5;
            RebuildDac();
        }
    }

    public CombinedWaveforms WaveformStrength
    {
        get => digital.WaveformStrength;
        set => digital.WaveformStrength = value;
    }

    public bool StrongPulseSaw
    {
        get => digital.StrongPulseSaw;
        set => digital.StrongPulseSaw = value;
    }

    public double DacLeakage
    {
        get => tuning.Leakage;
        set { tuning.Leakage = Unit(value); RebuildDac(); }
    }

    public double Offset6581
    {
        get => tuning.Offset;
        set { tuning.Offset = Unit(value); RebuildDac(); }
    }

    public double DcBlockerResistance
    {
        get => tuning.Resistance;
        set
        {
            tuning.Resistance = Unit(value);
            if (frequency != 0) external.Configure(frequency, tuning.Resistance);
        }
    }

    public int NoiseLevel
    {
        get => tuning.Noise;
        set
        {
            tuning.Noise = Math.Clamp(value, 0, 8);
            output.SetLevel(tuning.Noise);
        }
    }

    public bool FilterEnabled
    {
        get => tuning.Enabled;
        set
        {
            filter6581.Enable(value);
            filter8580.Enable(value);
            tuning.Enabled = value;
        }
    }

    public double FilterCurve6581
    {
        get => tuning.Curve6581;
        set { tuning.Curve6581 = Unit(value); filter6581.SetFilterCurve(tuning.Curve6581); }
    }

    public double FilterCurve8580
    {
        get => tuning.Curve8580;
        set { tuning.Curve8580 = Unit(value); filter8580.SetFilterCurve(tuning.Curve8580); }
    }

    // The unadjusted 6581 starts at 20 µA/V². Explicit values map to 1 + 39*x.
    public double FilterRange6581
    {
        get => tuning.Range6581;
        set { tuning.Range6581 = Unit(value); filter6581.SetFilterRange(tuning.Range6581); }
    }

    public CapsType Capacitors6581
    {
        get => tuning.Caps;
        set
        {
            if (value is not (CapsType.Pf2200 or CapsType.Pf470 or CapsType.Pf330))
                throw new ArgumentOutOfRangeException(nameof(value));
            filter6581.SetCaps(value);
            tuning.Caps = value;
        }
    }

    private static double Unit(double value) => double.IsFinite(value)
        ? Math.Clamp(value, 0, 1)
        : throw new ArgumentOutOfRangeException(nameof(value));

    [Obsolete("Use Capacitors6581 to choose from all three supported values.")]
    public void EnableOld6581Caps(bool enabled) =>
        Capacitors6581 = enabled ? CapsType.Pf2200 : CapsType.Pf470;

    public bool TrySetChipModel(ChipModel model)
    {
        if (!Enum.IsDefined(model)) return false;
        Model = model;
        return true;
    }

    public bool TrySetCombinedWaveforms(CombinedWaveforms strength)
    {
        if (!Enum.IsDefined(strength)) return false;
        WaveformStrength = strength;
        return true;
    }

    private void RebuildDac()
    {
        var env = new Dac(8);
        env.KinkedDac(Model, DacLeakage);
        for (int i = 0; i < envelopeDac.Length; i++)
            envelopeDac[i] = (float)env.GetOutput(i);

        var osc = new Dac(12);
        osc.KinkedDac(Model, DacLeakage);
        bool saturate = Model == ChipModel.Mos6581;
        int offset = saturate ? 0x380 + (int)((1.0 - Offset6581) * 0x200) : 0x800;
        double zero = osc.GetOutput(offset, saturate);
        for (int i = 0; i < oscillatorDac.Length; i++)
            oscillatorDac[i] = (float)(osc.GetOutput(i, saturate) - zero);
        filter.Restart();
    }

    /// <summary>Hardware reset. For power-on state, construct a new chip.</summary>
    public void Reset()
    {
        digital.Reset();
        filter6581.Reset();
        filter8580.Reset();
        external.Reset();
        resampler?.Reset();
        output.Reset();
    }

    public void SetPaddle(byte x, byte y) => digital.SetPaddle(x, y);
    public byte Peek(int offset) => digital.Peek(offset);
    public byte Read(int offset) => digital.Read(offset);

    /// <summary>Like residfp::input(int), forward the low 16 bits as a signed sample.</summary>
    public void Input(int value) => Input(unchecked((short)value));

    /// <summary>Set the external analog input until the next call.</summary>
    public void Input(short value)
    {
        filter6581.Input(value);
        filter8580.Input(value);
    }

    public void Write(int offset, byte value)
    {
        digital.Write(offset, value);
        // Both models see bus writes, even when one is inactive.
        switch (offset)
        {
            case 0x15: filter6581.WriteFcLo(value); filter8580.WriteFcLo(value); break;
            case 0x16: filter6581.WriteFcHi(value); filter8580.WriteFcHi(value); break;
            case 0x17: filter6581.WriteResFilt(value); filter8580.WriteResFilt(value); break;
            case 0x18: filter6581.WriteModeVol(value); filter8580.WriteModeVol(value); break;
        }
    }

    public void ClockDigital(int cycles) => digital.ClockDigital(cycles);
    public void ClockSilent(int cycles) => digital.ClockSilent(cycles);

    /// <summary>Capture the complete running chip, including resampler history and noise.</summary>
    public SidState SaveState()
    {
        var saved = (Sid)MemberwiseClone();
        saved.CopyFrom(this);
        return new SidState(saved);
    }

    /// <summary>Resume a managed snapshot. A snapshot can be restored multiple times.</summary>
    public void RestoreState(SidState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        CopyFrom(state.Source);
    }

    private void CopyFrom(Sid source)
    {
        tuning = source.tuning;
        scale = source.scale;
        frequency = source.frequency;
        samplingFrequency = source.samplingFrequency;
        method = source.method;
        digital = source.digital.Copy();
        filter6581 = (Filter6581)source.filter6581.Copy();
        filter8580 = (Filter8580)source.filter8580.Copy();
        filter = Model == ChipModel.Mos6581 ? filter6581 : filter8580;
        external = source.external.Copy();
        output = source.output.Copy();
        resampler = source.resampler?.Copy();
        oscillatorDac = (float[])source.oscillatorDac.Clone();
        envelopeDac = (float[])source.envelopeDac.Clone();
    }

    /// <summary>Install a fresh resampler. Rates are in Hz. None emits one sample per SID cycle.</summary>
    public void SetSamplingParameters(double clockFrequency, SamplingMethod method, double samplingFrequency)
    {
        if (!double.IsFinite(clockFrequency) || clockFrequency <= 0)
            throw new ArgumentOutOfRangeException(nameof(clockFrequency));
        resampler = Resampler.Create(clockFrequency, method, samplingFrequency);
        this.samplingFrequency = samplingFrequency;
        this.method = method;
        frequency = clockFrequency;
        external.Configure(frequency, DcBlockerResistance);
    }

    public bool TrySetSamplingParameters(double clockFrequency, SamplingMethod method, double samplingFrequency)
    {
        try { SetSamplingParameters(clockFrequency, method, samplingFrequency); }
        catch (ArgumentOutOfRangeException) { return false; }
        return true;
    }

    /// <summary>Exact number of samples for the next block at the current fractional phase.</summary>
    public int GetOutputCount(int cycles)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cycles);
        return (resampler ?? throw new InvalidOperationException("Call SetSamplingParameters before rendering."))
            .GetOutputCount(cycles);
    }

    /// <summary>Run exactly cycles clocks and return the number of signed 16-bit samples written.</summary>
    public int Clock(int cycles, Span<short> samples)
    {
        if (GetOutputCount(cycles) > samples.Length)
            throw new ArgumentException("Insufficient output space for the requested cycles.", nameof(samples));
        digital.Advance(cycles, false, this, samples, false, out int produced);
        return produced;
    }

    /// <summary>Fill the destination and return the number of SID cycles consumed.</summary>
    public int Clock(Span<short> samples)
    {
        if (samples.IsEmpty) return 0;
        if (GetOutputCount(int.MaxValue) < samples.Length)
            throw new ArgumentOutOfRangeException(nameof(samples), "The cycle count would exceed Int32.MaxValue.");
        return digital.Advance(int.MaxValue, false, this, samples, true, out _);
    }

    // Voice DAC values are rounded to float before amplitude modulation. Moving
    // that rounding into the filter can change a later 16-bit table index.
    internal bool Sample(uint w0, uint w1, uint w2, byte e0, byte e1, byte e2, out short sample)
    {
        int filtered = filter.Clock(
            oscillatorDac[w0] * envelopeDac[e0],
            oscillatorDac[w1] * envelopeDac[e1],
            oscillatorDac[w2] * envelopeDac[e2], e0, e1, e2);
        if (!resampler!.Input(external.Clock(filtered + short.MinValue)))
        {
            sample = 0;
            return false;
        }
        sample = OutputStage.SoftClip((scale * resampler.Output()) / 2 + output.Noise());
        return true;
    }
}

/// <summary>Opaque, reusable in-memory state. Independent of native C++ object layout.</summary>
public sealed class SidState
{
    internal SidState(Sid snapshot) => Source = snapshot;
    internal Sid Source { get; }
}
