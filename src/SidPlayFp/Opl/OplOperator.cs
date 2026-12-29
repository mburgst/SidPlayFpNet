// SPDX-License-Identifier: MIT
// C# port of libsidplayfp 3.3.0 src/libs/emu8950 (emu8950 1.2.5), 2026-12-29.
// Copyright (C) 2001-2026 Mitsutaka Okazaki. See licenses/emu8950.txt.

namespace SidPlayFp.Opl;

/// <summary>One of 18 operators. The phase accumulator has 20 bits, the envelope
/// 9 bits. Level and envelope writes are committed at the next synthesis tick.</summary>
internal struct OplOperator
{
    private enum Stage { Attack, Decay, Sustain, Release }

    private static readonly ushort[] Exponential = BuildExponential();
    private static readonly ushort[] Waves = BuildWaves();
    private static readonly ushort[] KeyLevels = BuildKeyLevels();
    private static ReadOnlySpan<byte> Multiplier => [1, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 20, 24, 24, 30, 30];
    private static ReadOnlySpan<byte> NormalSteps =>
    [
        0,1,0,1,0,1,0,1, 0,1,0,1,1,1,0,1,
        0,1,1,1,0,1,1,1, 0,1,1,1,1,1,1,1
    ];
    private static ReadOnlySpan<byte> FastSteps =>
    [
        1,1,1,1,1,1,1,1, 1,1,1,2,1,1,1,2,
        1,2,1,2,1,2,1,2, 1,2,2,2,1,2,2,2
    ];

    private const int UpdateRate = 1, UpdateLevels = 2, UpdateAll = 3;
    private Stage stage;
    private int changes, envelope, totalLevel, keyScale, highRate, lowRate, shift;
    private int phase, block, frequency, wave, current, previous;
    private byte control, level, attackDecay, sustainRelease;
    internal int Feedback;
    internal bool KeepPhase;
    internal readonly int Phase => phase >> 10;

    internal void Reset()
    {
        this = default;
        stage = Stage.Release;
        envelope = 511;
    }

    private static ushort[] BuildExponential()
    {
        var table = new ushort[256];
        for (int i = 0; i < table.Length; i++)
            table[i] = (ushort)Math.Round((Math.Pow(2, i / 256.0) - 1) * 1024);
        return table;
    }

    private static ushort[] BuildWaves()
    {
        // These are the generating equations of the two integer ROMs in emu8950.c.
        var table = new ushort[4 * 1024];
        for (int i = 0; i < 256; i++)
        {
            ushort v = (ushort)Math.Round(-Math.Log2(Math.Sin((i + 0.5) * Math.PI / 512)) * 256);
            table[i] = table[511 - i] = v;
        }
        for (int x = 0; x < 1024; x++)
        {
            if (x >= 512) table[x] = (ushort)(0x8000 | table[1023 - x]);
            table[1024 + x] = x < 512 ? table[x] : (ushort)0xfff;
            table[2048 + x] = table[x & 511];
            table[3072 + x] = (x & 256) == 0 ? table[x & 511] : (ushort)0xfff;
        }
        return table;
    }

    private static ushort[] BuildKeyLevels()
    {
        ReadOnlySpan<double> db = [0, 9, 12, 13.875, 15, 16.125, 16.875, 17.625,
            18, 18.75, 19.125, 19.5, 19.875, 20.25, 20.625, 21];
        var table = new ushort[8 * 16 * 4];
        for (int b = 0; b < 8; b++)
        for (int f = 0; f < 16; f++)
        for (int k = 1; k < 4; k++)
        {
            int value = (int)(db[f] * 2 - 6 * (7 - b));
            int kx = ((k & 1) << 1) | (k >> 1);
            if (value > 0) table[(b * 16 + f) * 4 + k] = (ushort)((value >> (3 - kx)) / 0.1875);
        }
        return table;
    }

    internal void Write(int group, byte value)
    {
        switch (group)
        {
            case 0x20: control = value; changes = UpdateAll; break;
            case 0x40: level = value; changes = UpdateAll; break;
            case 0x60: attackDecay = value; changes |= UpdateRate; break;
            case 0x80: sustainRelease = value; changes |= UpdateRate; break;
            case 0xe0: wave = (value & 3) << 10; break;
        }
    }

    internal void SetPitch(int fnum, int octave)
    {
        frequency = fnum;
        block = octave;
        changes = UpdateAll;
    }

    private readonly int KeyScale(bool noteSelect)
    {
        if ((control & 16) == 0) return block >> 1;
        int bit = frequency >> 9;
        if (noteSelect) bit &= frequency >> 8;
        return (block << 1) + bit;
    }

    internal void Key(bool on, bool noteSelect)
    {
        if (!on) stage = Stage.Release;
        else
        {
            keyScale = KeyScale(noteSelect);
            if ((attackDecay >> 4) + (keyScale >> 2) >= 15)
            {
                stage = Stage.Decay;
                envelope = 0;
            }
            else stage = Stage.Attack;
            if (!KeepPhase) phase = 0;
        }
        changes |= UpdateRate;
    }

    private void Commit(bool noteSelect)
    {
        if ((changes & UpdateLevels) != 0)
        {
            int index = ((block << 4) | (frequency >> 6)) * 4 + (level >> 6);
            totalLevel = KeyLevels[index] + ((level & 63) << 2);
            keyScale = KeyScale(noteSelect);
        }
        int rate = stage switch
        {
            Stage.Attack => attackDecay >> 4,
            Stage.Decay => attackDecay & 15,
            Stage.Sustain when (control & 32) != 0 => 0,
            _ => sustainRelease & 15
        };
        highRate = rate == 0 ? 0 : Math.Min(15, rate + (keyScale >> 2));
        lowRate = rate == 0 ? 0 : keyScale & 3;
        shift = highRate is > 0 and < 12 ? 12 - highRate : 0;
        changes = 0;
    }

    internal void Advance(ushort counter, int pitchPhase, bool deep, bool noteSelect, int test)
    {
        if (changes != 0) Commit(noteSelect);
        if (highRate > 0 && (counter & ((1 << shift) - 1)) == 0)
        {
            int i = lowRate * 8 + ((counter >> shift) & 7);
            int step = highRate switch
            {
                13 => FastSteps[i],
                14 => FastSteps[i] << 1,
                15 => stage == Stage.Attack ? 0 : 4,
                _ => NormalSteps[i]
            };
            if (stage == Stage.Attack)
            {
                if (envelope > 0) envelope += (~envelope * step) >> 3;
            }
            else envelope = Math.Min(511, envelope + step);
        }
        if (stage == Stage.Attack && envelope == 0)
        {
            stage = Stage.Decay;
            changes |= UpdateRate;
        }
        else if (stage == Stage.Decay && (sustainRelease >> 4) != 15 && (envelope >> 4) == (sustainRelease >> 4))
        {
            stage = Stage.Sustain;
            changes |= UpdateRate;
        }
        if ((test & 1) != 0) envelope = 0;

        int pm = 0;
        if ((control & 64) != 0)
        {
            int amount = frequency >> 7;
            pm = (pitchPhase >> 19) switch
            {
                1 or 3 => amount >> 1,
                2 => amount,
                5 or 7 => -(amount >> 1),
                6 => -amount,
                _ => 0
            };
            if (!deep) pm >>= 1;
        }
        if ((test & 4) != 0) phase = 0;
        int increment = ((frequency + pm) * Multiplier[control & 15] << block) >> 1;
        phase = (phase + increment) & 0xfffff;
    }

    internal readonly int Linear(int angle, int am = 0)
    {
        if (envelope >= 0x1f0) return 0;
        int attenuation = Math.Min(511, envelope + totalLevel + am) << 3;
        int logarithm = Waves[wave + (angle & 1023)] + attenuation;
        int value = (Exponential[(logarithm & 255) ^ 255] + 1024) >> ((logarithm & 0x7f00) >> 8);
        return ((logarithm & 0x8000) != 0 ? ~value : value) << 1;
    }

    internal int Output(int modulation, int amplitude)
    {
        if (Feedback != 0) modulation = (previous + current) >> (9 - Feedback);
        previous = current;
        current = Linear(Phase + modulation, (control & 128) != 0 ? amplitude : 0);
        return current;
    }
}
