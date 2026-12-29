// SPDX-License-Identifier: GPL-2.0-or-later
using ReSidFp;

namespace Checks;

internal static class StateChecks
{
    internal static void Run()
    {
        foreach (var model in Enum.GetValues<ChipModel>())
            foreach (var method in Enum.GetValues<SamplingMethod>())
                RoundTrip(model, method);
    }

    private static Sid Prepare(ChipModel model, SamplingMethod method)
    {
        var chip = new Sid(model)
        {
            WaveformStrength = CombinedWaveforms.Weak, StrongPulseSaw = true,
            DacLeakage = 0.63, Offset6581 = 0.8, DcBlockerResistance = 0.31,
            FilterCurve6581 = 0.42, FilterCurve8580 = 0.57,
            FilterRange6581 = 0.37, Capacitors6581 = CapsType.Pf330, NoiseLevel = 7
        };
        chip.SetSamplingParameters(985_248, method, 48_000);
        chip.SetPaddle(0x35, 0xab);
        chip.Input(-9137);
        // Noise, synchronized pulse+saw and ring modulation through a resonant filter.
        chip.Write(0x01, 0xb7);
        chip.Write(0x04, 0x81);
        chip.Write(0x08, 0x8b);
        chip.Write(0x0a, 6);
        chip.Write(0x0b, 0x63);
        chip.Write(0x0f, 0xe9);
        chip.Write(0x14, 0xc3);
        chip.Write(0x12, 0x15);
        chip.Write(0x16, 0x7e);
        chip.Write(0x17, 0xaf);
        chip.Write(0x18, 0x3f);

        // Fill the interpolation history and stop seven clocks past an output.
        chip.Clock(new short[method == SamplingMethod.None ? 4093 : 211]);
        chip.Write(0x15, 5);
        chip.Clock(7, stackalloc short[7]);
        return chip;
    }

    private static short[] Continue(Sid chip)
    {
        var pcm = new short[chip.GetOutputCount(4099)];
        int split = chip.Clock(2053, pcm);
        chip.Write(0x12, 0x14);
        chip.Input(7259);
        chip.Write(0x18, 0x5d);
        if (split + chip.Clock(2046, pcm.AsSpan(split)) != pcm.Length)
            throw new InvalidOperationException("Snapshot continuation lost its sample phase.");
        return pcm;
    }

    private static void RoundTrip(ChipModel model, SamplingMethod method)
    {
        Sid source = Prepare(model, method);
        byte osc = source.Peek(0x1b), env = source.Peek(0x1c);
        SidState state = source.SaveState();
        short[] expected = Continue(Prepare(model, method));
        Check(source, "save");

        var independent = new Sid();
        independent.RestoreState(state);
        source.RestoreState(state);
        Check(source, "same chip");

        // A live branch must be free to alter its configuration and sample history.
        source.Model = model == ChipModel.Mos6581 ? ChipModel.Csg8580 : ChipModel.Mos6581;
        source.SetSamplingParameters(1_022_730, SamplingMethod.Decimate, 44_100);
        source.Reset();
        source.FilterRange6581 = 0.85;
        source.Capacitors6581 = CapsType.Pf2200;
        source.NoiseLevel = 0;
        source.SetPaddle(0, 0);
        source.Write(0x18, 0xf0);
        source.Clock(stackalloc short[31]);
        Check(independent, "independent chip");

        source.RestoreState(state);
        Check(source, "reused snapshot");

        void Check(Sid chip, string branch)
        {
            if (chip.Model != model || chip.NoiseLevel != 7 || !chip.StrongPulseSaw ||
                chip.WaveformStrength != CombinedWaveforms.Weak || chip.Capacitors6581 != CapsType.Pf330 ||
                chip.FilterRange6581 != 0.37 || chip.FilterCurve6581 != 0.42 || chip.FilterCurve8580 != 0.57 ||
                chip.DacLeakage != 0.63 || chip.Offset6581 != 0.8 || chip.DcBlockerResistance != 0.31 ||
                chip.Peek(0) != 5 || chip.Peek(0x19) != 0x35 || chip.Peek(0x1a) != 0xab ||
                chip.Peek(0x1b) != osc || chip.Peek(0x1c) != env)
                throw new InvalidOperationException($"Snapshot configuration mismatch for {model}/{method}, {branch}.");
            if (!Continue(chip).AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException($"Snapshot PCM mismatch for {model}/{method}, {branch}.");
        }
    }
}
