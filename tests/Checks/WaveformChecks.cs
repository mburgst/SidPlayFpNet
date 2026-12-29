// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of the noise-writeback test and additional checks, 2026-12-29.
// Based on libresidfp v1.3.1 tests/TestWaveformGenerator.cpp.
// Copyright (C) 2014-2023 Leandro Nini

using System;
using ReSidFp;

namespace Checks;

internal static class WaveformChecks
{
    internal static void Run()
    {
        NoiseWriteback();
        NoisePipeline();
        PulseAndTest();
        RingModulation();
        Synchronization();
        foreach (bool is6581 in new[] { true, false })
        {
            SawAndReset(is6581);
            FloatingDac(is6581);
            PulseSawFeedback(is6581, strong: false);
            PulseSawFeedback(is6581, strong: true);
        }
    }

    private static WaveformGenerator Create(bool is6581 = true)
    {
        var wave = new WaveformGenerator();
        wave.SetModel(is6581);
        wave.SetWaveformModels(WaveformCalculator.WaveTable);
        wave.SetPulldownModels(WaveformCalculator.GetPulldownTable(
            is6581 ? ChipModel.Mos6581 : ChipModel.Csg8580, CombinedWaveforms.Average));
        wave.SetOtherWaveforms(wave, wave);
        wave.Reset();
        return wave;
    }

    private static uint Step(WaveformGenerator wave)
    {
        wave.Clock();
        return wave.Output();
    }

    private static void Equal(uint expected, uint actual, string label)
    {
        if (expected != actual)
            throw new InvalidOperationException($"{label}: expected 0x{expected:x}, got 0x{actual:x}");
    }

    private static void NoiseWriteback()
    {
        var wave = Create();
        wave.WriteControlReg(0x88);
        Step(wave);
        wave.WriteControlReg(0x90);
        Step(wave);

        ReadOnlySpan<byte> expected = [0xfc, 0x6c, 0xd8, 0xb1, 0xd8, 0x6a, 0xb1, 0xf0];
        foreach (byte value in expected)
        {
            wave.WriteControlReg(0x88);
            Step(wave);
            wave.WriteControlReg(0x80);
            Step(wave);
            Equal(value, wave.ReadOsc(), "noise writeback on TEST release");
        }
    }

    private static void NoisePipeline()
    {
        var wave = Create();
        wave.WriteControlReg(0x80);
        wave.WriteFreqHi(0xff);
        wave.WriteFreqLo(0xff);
        // Bit 19 rises on cycles 3 and 19. The second shift clears DAC bit 5.
        for (int i = 1; i <= 20; i++)
            Equal(0xfe0, Step(wave), "noise before second shift");
        Equal(0xfc0, Step(wave), "noise two cycles after bit 19 rises");
    }

    private static void SawAndReset(bool is6581)
    {
        var wave = Create(is6581);
        Equal(0x555555, wave.ReadAccumulator(), "power-up accumulator");
        wave.WriteFreqLo(0xff);
        wave.WriteFreqHi(0xff);
        Equal(0xffff, wave.ReadFreq(), "frequency register");
        wave.WriteControlReg(0x20);
        Equal(0x565, Step(wave), "saw cycle one");
        Equal(is6581 ? 0x56u : 0x55u, wave.ReadOsc(), "OSC3 cycle one");
        Equal(0x575, Step(wave), "saw cycle two");
        Equal(is6581 ? 0x57u : 0x56u, wave.ReadOsc(), "OSC3 cycle two");
        wave.Reset();
        Equal(0x575553, wave.ReadAccumulator(), "reset preserves accumulator");
        Equal(0, wave.ReadFreq(), "reset frequency");
        Equal(0, wave.ReadOsc(), "reset OSC3");
    }

    private static void PulseAndTest()
    {
        var wave = Create();
        wave.WritePwHi(0xf5);
        wave.WritePwLo(0x56);
        wave.WriteControlReg(0x40);
        Equal(0xfff, Step(wave), "initial pulse level");
        wave.WriteFreqHi(0x10);
        Equal(0, Step(wave), "delayed pulse comparator");
        Equal(0xfff, Step(wave), "12-bit pulse width");
        wave.WriteControlReg(0x48);
        Equal(0, wave.ReadAccumulator(), "TEST clears accumulator");
        Equal(0xfff, Step(wave), "TEST forces pulse high");
        Equal(0xfff, Step(wave), "TEST holds pulse high");
        Equal(0, wave.ReadAccumulator(), "TEST holds accumulator");
    }

    private static void RingModulation()
    {
        var wave = Create();
        var source = Create();
        wave.SetOtherWaveforms(source, source);
        wave.WriteControlReg(0x10);
        Equal(0xaaa, Step(wave), "triangle");
        wave.WriteControlReg(0x14);
        Equal(0x554, Step(wave), "ring-modulated triangle");
        wave.WriteControlReg(0x24);
        Equal(0x555, Step(wave), "ring leaves saw unchanged");
    }

    private static void Synchronization()
    {
        var first = Create();
        var second = Create();
        var third = Create();
        first.SetOtherWaveforms(third, second);
        second.SetOtherWaveforms(first, third);
        third.SetOtherWaveforms(second, first);
        second.WriteControlReg(0x02);
        third.WriteControlReg(0x02);
        first.WriteFreqLo(0xff);
        first.WriteFreqHi(0xff);
        second.WriteFreqLo(0xff);
        second.WriteFreqHi(0xff);

        for (int i = 0; i < 43; i++)
        {
            first.Clock();
            second.Clock();
            third.Clock();
            first.Synchronize();
            second.Synchronize();
            third.Synchronize();
        }
        Equal(0x80552a, first.ReadAccumulator(), "source MSB rise");
        Equal(0, second.ReadAccumulator(), "hard sync");
        Equal(0x555555, third.ReadAccumulator(), "simultaneous sync suppresses second reset");
    }

    private static void PulseSawFeedback(bool is6581, bool strong)
    {
        var wave = Create(is6581);
        wave.SetStrongPS(strong);
        wave.WritePwHi(0x0f);
        wave.WritePwLo(0xff);
        wave.WriteFreqHi(0xff);
        wave.WriteFreqLo(0xff);
        wave.WriteControlReg(0x60);
        for (int i = 0; i < 43; i++)
            Step(wave);
        Equal(is6581 && !strong ? 0x00552au : 0x80552au, wave.ReadAccumulator(), "pulse+saw MSB feedback");
    }

    private static void FloatingDac(bool is6581)
    {
        var wave = Create(is6581);
        wave.WriteControlReg(0x40);
        Equal(0xfff, Step(wave), "full pulse");
        wave.WriteControlReg(0);
        int ttl = is6581 ? 54_000 : 800_000;
        int fade = is6581 ? 1_400 : 50_000;
        for (int i = 1; i < ttl; i++)
            Step(wave);
        Equal(0xff, wave.ReadOsc(), "floating output held");
        Equal(0x7ff, Step(wave), "first floating output fade");
        for (int i = 1; i < fade; i++)
            Step(wave);
        Equal(0x3ff, Step(wave), "second floating output fade");
    }
}
