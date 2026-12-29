// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2026 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// 2026-12-29: C# port of libresidfp 1.3.1, src/WaveformCalculator.h and .cpp.

namespace ReSidFp;

/// <summary>Builds shared 12-bit waveform tables. Treat the published rows as read-only.</summary>
internal static class WaveformCalculator
{
    private const int Bits = 12;
    private const int TableSize = 1 << Bits;

    internal static short[][] WaveTable { get; } = BuildWaveTable();

    internal static short[][] GetPulldownTable(ChipModel model, CombinedWaveforms strength) =>
        (model, strength) switch
        {
            (ChipModel.Mos6581, CombinedWaveforms.Average) => Average6581.Value,
            (ChipModel.Csg8580, CombinedWaveforms.Average) => Average8580.Value,
            (ChipModel.Mos6581, CombinedWaveforms.Weak) => Weak6581.Value,
            (ChipModel.Csg8580, CombinedWaveforms.Weak) => Weak8580.Value,
            (ChipModel.Mos6581, CombinedWaveforms.Strong) => Strong6581.Value,
            (ChipModel.Csg8580, CombinedWaveforms.Strong) => Strong8580.Value,
            (ChipModel.Mos6581 or ChipModel.Csg8580, _) => throw new ArgumentOutOfRangeException(nameof(strength)),
            _ => throw new ArgumentOutOfRangeException(nameof(model))
        };

    private static short[][] BuildWaveTable()
    {
        short[][] table = [new short[TableSize], new short[TableSize], new short[TableSize], new short[TableSize]];
        for (int saw = 0; saw < TableSize; saw++)
        {
            int triangle = ((saw & 0x800) == 0 ? saw : saw ^ 0xfff) << 1;
            table[0][saw] = 0xfff;
            table[1][saw] = (short)triangle;
            table[2][saw] = (short)saw;
            table[3][saw] = (short)(saw & (saw << 1));
        }
        return table;
    }

    private enum Distance { Exponential, Linear, Quadratic }

    private readonly record struct Config(
        Distance Function, float Threshold, float TopBit, float PulseStrength, float Distance1, float Distance2)
    {
        internal float Weight(float distance, int i) => Function switch
        {
            // C++ std::pow(float, int) promotes to double before the result is stored as float.
            Distance.Exponential => (float)Math.Pow(distance, -i),
            Distance.Linear => 1f / (1f + i * distance),
            Distance.Quadratic => 1f / (1f + (i * i) * distance),
            _ => throw new ArgumentOutOfRangeException(nameof(Function))
        };
    }

    private static short[][] BuildPulldownTable(ReadOnlySpan<Config> configs)
    {
        var table = new short[configs.Length][];
        Span<float> weights = stackalloc float[Bits * 2 + 1];
        for (int row = 0; row < configs.Length; row++)
        {
            Config config = configs[row];
            weights[Bits] = 1f;
            for (int i = 1; i <= Bits; i++)
            {
                weights[Bits - i] = config.Weight(config.Distance1, i);
                weights[Bits + i] = config.Weight(config.Distance2, i);
            }

            var output = new short[TableSize];
            for (int wave = 0; wave < output.Length; wave++)
                output[wave] = CalculatePulldown(weights, config, wave);
            table[row] = output;
        }
        return table;
    }

    // Each low DAC input pulls down its neighbors. The weight depends on both
    // distance and direction. Keep the sum and subtraction in upstream order
    // because rounding near the threshold can flip the resulting bit.
    private static short CalculatePulldown(ReadOnlySpan<float> weights, Config config, int wave)
    {
        Span<float> bits = stackalloc float[Bits];
        for (int i = 0; i < Bits; i++)
            bits[i] = (wave >> i) & 1;
        bits[Bits - 1] *= config.TopBit;

        int value = 0;
        for (int bit = 0; bit < Bits; bit++)
        {
            if (bits[bit] == 0f)
                continue;

            float sum = 0f;
            float totalWeight = 0f;
            for (int neighbor = 0; neighbor < Bits; neighbor++)
            {
                if (neighbor == bit)
                    continue;

                float weight = weights[bit - neighbor + Bits];
                sum += (1f - bits[neighbor]) * weight;
                totalWeight += weight;
            }

            float pulldown = (sum - config.PulseStrength) / totalWeight;
            if (1f - pulldown > config.Threshold)
                value |= 1 << bit;
        }
        return (short)value;
    }

    // Fitted chip parameters from https://github.com/libsidplayfp/combined-waveforms.
    // Each group follows the upstream order TS, PT, PS, PTS and estimated NP.
    // Each Lazy publishes a complete table once, independently of other models.

    // 6581 R3 0486S sampled by Trurl
    private static readonly Lazy<short[][]> Average6581 = new(() => BuildPulldownTable([
        new(Distance.Exponential, 0.79111582f, 1.06053483f, 0f, 1.97922957f, 2.67848182f),
        new(Distance.Linear, 0.941692829f, 1f, 1.80072665f, 0.033124879f, 0.232303441f),
        new(Distance.Linear, 1.09394681f, 1.42332006f, 3.44251633f, 0.0797301158f, 0.102444135f),
        new(Distance.Linear, 1.53609717f, 0.0391017497f, 1.67601228f, 1.44580793f, 1.42448807f),
        new(Distance.Exponential, 0.96f, 1f, 2.5f, 1.1f, 1.2f)
    ]));

    // 8580 R5 1088 sampled by reFX-Mike
    private static readonly Lazy<short[][]> Average8580 = new(() => BuildPulldownTable([
        new(Distance.Exponential, 0.853578329f, 1.09615636f, 0f, 1.8819375f, 6.80794907f),
        new(Distance.Exponential, 0.929835618f, 1f, 1.12836814f, 1.10453653f, 1.48065746f),
        new(Distance.Quadratic, 0.911938608f, 0.996440411f, 1.2278074f, 0.000117214302f, 0.18948476f),
        new(Distance.Exponential, 0.938004673f, 1.04827631f, 1.21178246f, 0.915959001f, 1.42698038f),
        new(Distance.Exponential, 0.95f, 1f, 1.15f, 1f, 1.45f)
    ]));

    // 6581 R2 4383 sampled by ltx128
    private static readonly Lazy<short[][]> Weak6581 = new(() => BuildPulldownTable([
        new(Distance.Exponential, 0.946056068f, 26.9527836f, 0f, 6.38644743f, 3.61852479f),
        new(Distance.Linear, 1.01262534f, 1f, 2.46070528f, 0.0537485816f, 0.0986242667f),
        new(Distance.Linear, 0.760607481f, 0.0588437207f, 0.407531887f, 0.0994859114f, 0.000200334835f),
        new(Distance.Linear, 1.10582423f, 0.578988612f, 1.94850934f, 0.0783150643f, 0.300926387f),
        new(Distance.Exponential, 0.96f, 1f, 2.5f, 1.1f, 1.2f)
    ]));

    // 8580 R5 4887 sampled by reFX-Mike
    private static readonly Lazy<short[][]> Weak8580 = new(() => BuildPulldownTable([
        new(Distance.Exponential, 0.812351167f, 1.1727736f, 0f, 1.87459648f, 2.31578159f),
        new(Distance.Exponential, 0.917997837f, 1f, 1.01248944f, 1.05761552f, 1.37529826f),
        new(Distance.Quadratic, 0.969898582f, 1.00785899f, 1.30233467f, 0.00962228701f, 0.146903187f),
        new(Distance.Exponential, 0.941834152f, 1.06401193f, 0.991132736f, 0.995310068f, 1.41105855f),
        new(Distance.Exponential, 0.95f, 1f, 1.15f, 1f, 1.45f)
    ]));

    // 6581 R2 0384 sampled by Trurl
    private static readonly Lazy<short[][]> Strong6581 = new(() => BuildPulldownTable([
        new(Distance.Exponential, 0.714277208f, 0.00729158986f, 0f, 2.12244034f, 1.66707671f),
        new(Distance.Linear, 0.924780309f, 1f, 1.96809769f, 0.0888123438f, 0.234606609f),
        new(Distance.Linear, 1.02248156f, 1.36571658f, 3.66920304f, 0.00203792308f, 0.0826661736f),
        new(Distance.Linear, 0.891591191f, 1.88450027f, 1.33901846f, 0.134212971f, 0.293466389f),
        new(Distance.Exponential, 0.96f, 1f, 2.5f, 1.1f, 1.2f)
    ]));

    // 8580 R5 1489 sampled by reFX-Mike
    private static readonly Lazy<short[][]> Strong8580 = new(() => BuildPulldownTable([
        new(Distance.Exponential, 0.89762634f, 56.7594185f, 0f, 7.68995237f, 12.0754194f),
        new(Distance.Exponential, 0.871706188f, 1f, 1.44852948f, 1.05926013f, 1.43830109f),
        new(Distance.Quadratic, 0.892224431f, 1.22416508f, 1.74952936f, 0.0251259189f, 0.13089405f),
        new(Distance.Linear, 0.91124934f, 0.963609755f, 0.909965038f, 1.07445884f, 1.82399702f),
        new(Distance.Exponential, 0.95f, 1f, 1.15f, 1f, 1.45f)
    ]));
}
