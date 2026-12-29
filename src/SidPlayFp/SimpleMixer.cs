// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 simpleMixer.cpp and .h, 2026-12-29.
// Copyright 2011-2026 Leandro Nini, 2007-2010 Antti Lankila and 2000 Simon White.
using SidPlayFp.C64;

namespace SidPlayFp;

internal sealed class SimpleMixer
{
    private const int One = 1 << 16;
    private readonly bool stereo, panned, withOpl;
    private readonly int scale, left, right;
    private readonly SidPan[] positions;
    private short[] output = [];
    private int length;

    internal ReadOnlySpan<short> Samples => output.AsSpan(0, length);

    internal SimpleMixer(SidTune tune, int chipCount, bool stereo, bool withOpl)
    {
        this.stereo = stereo;
        this.withOpl = withOpl;
        panned = withOpl || tune.HasPanning || chipCount > 3;
        positions = new SidPan[chipCount];
        if (tune.HasPanning || chipCount > 3)
            for (int i = 0; i < Math.Min(chipCount, tune.Chips.Count); ++i)
                positions[i] = tune.Chips[i].Pan;
        int center = withOpl ? 1 : 0;
        scale = Gain(positions.Length + center);
        left = Gain(positions.Count(p => p != SidPan.Right) + center);
        right = Gain(positions.Count(p => p != SidPan.Left) + center);
    }

    private static int Gain(int count) => count == 0 ? 0 : (int)(One / Math.Sqrt(count));
    private static short Clip(long x) => (short)Math.Clamp(x, short.MinValue, short.MaxValue);

    internal void Clear() => length = 0;

    internal void Mix(SidDevice[] chips, int frames, ReadOnlySpan<short> opl)
    {
        length = frames * (stereo ? 2 : 1);
        if (output.Length < length) output = new short[length + 64];
        int j = 0;
        for (int i = 0; i < frames; i++)
        {
            if (!stereo)
            {
                int sum = withOpl ? opl[i] : 0;
                foreach (var chip in chips) sum += chip.Samples[i];
                // The native fixed matrices use a signed 32-bit product.
                long scaled = chips.Length <= 3 && !withOpl ? unchecked(sum * scale) : (long)sum * scale;
                output[j++] = Clip(scaled / One);
            }
            else if (panned)
            {
                long l = withOpl ? opl[i] : 0, r = l;
                for (int k = 0; k < chips.Length; k++)
                {
                    int sample = chips[k].Samples[i];
                    if (positions[k] != SidPan.Right) l += sample;
                    if (positions[k] != SidPan.Left) r += sample;
                }
                output[j++] = Clip(l * left / One);
                output[j++] = Clip(r * right / One);
            }
            else if (chips.Length == 1)
            {
                output[j++] = chips[0].Samples[i];
                output[j++] = chips[0].Samples[i];
            }
            else
            {
                int a = chips[0].Samples[i], b = chips[^1].Samples[i];
                int middle = chips.Length == 3 ? chips[1].Samples[i] : 0;
                output[j++] = Clip((long)((a + middle + 0.5 * b) * scale / One));
                output[j++] = Clip((long)((0.5 * a + middle + b) * scale / One));
            }
        }
    }
}
