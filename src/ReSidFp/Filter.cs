// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2004 Dag Lem <resid@nimrod.no>
// 2026-12-29: C# port of libresidfp 1.3.1, src/Filter.h and .cpp.

using System.Numerics;

namespace ReSidFp;

/// <summary>SID filter, voice routing, resonance, output mixer and volume amplifier.</summary>
internal abstract class Filter
{
    protected FilterModelConfig Model { get; private set; }
    protected Integrator HighPassIntegrator { get; private set; }
    protected Integrator BandPassIntegrator { get; private set; }
    protected int Fc { get; private set; }

    private readonly float mixerVoiceScale;
    private int mixerOffset, summerOffset, resonanceOffset, volumeOffset;
    private int vhp, vbp, vlp;
    private float external;
    private byte resFilt, modeVol;
    private bool enabled = true;
    private bool filter1, filter2, filter3, filterExternal;
    private bool voice3Off, lowPass, bandPass, highPass;

    protected Filter(FilterModelConfig model, Integrator hp, Integrator bp, float mixerVoiceScale)
    {
        Model = model;
        HighPassIntegrator = hp;
        BandPassIntegrator = bp;
        this.mixerVoiceScale = mixerVoiceScale;
    }

    protected abstract void UpdateCenterFrequency();
    internal abstract void SetFilterCurve(double curvePosition);

    internal Filter Copy()
    {
        // Keep the live routing flags and offsets, including the disabled state
        // where replaying the registers would select different mixer rows.
        var copy = (Filter)MemberwiseClone();
        copy.Model = Model.Copy();
        copy.HighPassIntegrator = HighPassIntegrator.Copy(copy.Model);
        copy.BandPassIntegrator = BandPassIntegrator.Copy(copy.Model);
        return copy;
    }

    internal void Restart()
    {
        HighPassIntegrator.Restart();
        BandPassIntegrator.Restart();
        vhp = vbp = vlp = 0;
    }

    // A SID reset writes the registers. Only a separate restart discharges the stages.
    internal void Reset()
    {
        WriteFcLo(0);
        WriteFcHi(0);
        WriteModeVol(0);
        WriteResFilt(0);
    }

    internal void Input(short input) => external = input / 65535f;

    internal void Transfer(NativeState state, int i, ref bool filterEnabled)
    {
        state.Field(400 + i * 4, ref vhp);
        state.Field(408 + i * 4, ref vbp);
        state.Field(416 + i * 4, ref vlp);
        state.Field(424 + i * 4, ref external);
        // State.h stores only the low byte, even though FC is an 11-bit register.
        byte fc = (byte)Fc, volume = (byte)(modeVol & 15);
        state.Field(432 + i, ref fc);
        state.Field(434 + i, ref volume);
        state.Field(436 + i, ref resFilt);
        state.Flag(438 + i, ref filter1);
        state.Flag(440 + i, ref filter2);
        state.Flag(442 + i, ref filter3);
        state.Flag(444 + i, ref filterExternal);
        state.Flag(446 + i, ref voice3Off);
        state.Flag(448 + i, ref highPass);
        state.Flag(450 + i, ref bandPass);
        state.Flag(452 + i, ref lowPass);
        state.Flag(454 + i, ref enabled);
        if (state.Reading)
        {
            NativeState.Require(volume <= 15 && external is >= -0.501f and <= 0.501f &&
                (uint)vhp <= ushort.MaxValue && (uint)vbp <= ushort.MaxValue && (uint)vlp <= ushort.MaxValue);
            if (i == 0) filterEnabled = enabled;
            else NativeState.Require(filterEnabled == enabled);
            Fc = fc;
            WriteResFilt(resFilt);
            WriteModeVol((byte)(volume | (lowPass ? 16 : 0) | (bandPass ? 32 : 0) |
                (highPass ? 64 : 0) | (voice3Off ? 128 : 0)));
        }
        HighPassIntegrator.Transfer(state, i, 0);
        BandPassIntegrator.Transfer(state, i, 1);
    }

    internal void Enable(bool value)
    {
        enabled = value;
        if (enabled)
            WriteResFilt(resFilt);
        else
            // Upstream keeps the table offsets until the next routing or mode write.
            filter1 = filter2 = filter3 = filterExternal = false;
    }

    internal void WriteFcLo(byte value)
    {
        Fc = (Fc & 0x7f8) | (value & 7);
        UpdateCenterFrequency();
    }

    internal void WriteFcHi(byte value)
    {
        Fc = (value << 3) | (Fc & 7);
        UpdateCenterFrequency();
    }

    internal void WriteResFilt(byte value)
    {
        resFilt = value;
        resonanceOffset = (value >> 4) << 16;
        if (enabled)
        {
            filter1 = (value & 1) != 0;
            filter2 = (value & 2) != 0;
            filter3 = (value & 4) != 0;
            filterExternal = (value & 8) != 0;
        }
        UpdateMixing();
    }

    internal void WriteModeVol(byte value)
    {
        modeVol = value;
        lowPass = (value & 0x10) != 0;
        bandPass = (value & 0x20) != 0;
        highPass = (value & 0x40) != 0;
        voice3Off = (value & 0x80) != 0;
        UpdateMixing();
    }

    private void UpdateMixing()
    {
        // Every input goes to either the filter or the mixer. Voice 3 can be
        // disconnected from the mixer independently of its route to the filter.
        int filtered = enabled ? BitOperations.PopCount((uint)resFilt & 0x0f) : 0;
        int mixed = 4 - filtered + BitOperations.PopCount((uint)modeVol & 0x70);
        if (!filter3 && voice3Off)
            mixed--;
        summerOffset = FilterModelConfig.SummerOffset(filtered);
        mixerOffset = FilterModelConfig.MixerOffset(mixed);
        volumeOffset = (modeVol & 0x0f) << 16;
    }

    // The 6581 uses slightly different input resistors on the direct route.
    private int MixerVoice(float wave, byte envelope) =>
        Model.GetNormalizedVoice(wave * mixerVoiceScale, envelope);

    internal ushort Clock(float wav1, float wav2, float wav3, byte env1, byte env2, byte env3)
    {
        int sum = 0;
        if (filter1) sum += Model.GetNormalizedVoice(wav1, env1);
        if (filter2) sum += Model.GetNormalizedVoice(wav2, env2);
        if (filter3) sum += Model.GetNormalizedVoice(wav3, env3);
        if (filterExternal) sum += Model.GetNormalizedVoice(external, 0);
        sum += vlp;
        sum += Model.Resonance[resonanceOffset + vbp];

        vhp = Model.Summer[summerOffset + sum];
        vbp = HighPassIntegrator.Solve(vhp);
        vlp = BandPassIntegrator.Solve(vbp);

        int filtered = 0;
        if (lowPass) filtered += vlp;
        if (bandPass) filtered += vbp;
        if (highPass) filtered += vhp;

        int mix = 0;
        if (!filter1) mix += MixerVoice(wav1, env1);
        if (!filter2) mix += MixerVoice(wav2, env2);
        if (!filter3 && !voice3Off) mix += MixerVoice(wav3, env3);
        if (!filterExternal) mix += MixerVoice(external, 0);
        mix += filtered;

        return Model.Volume[volumeOffset + Model.Mixer[mixerOffset + mix]];
    }
}
