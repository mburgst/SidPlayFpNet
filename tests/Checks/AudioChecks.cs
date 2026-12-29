// SPDX-License-Identifier: GPL-2.0-or-later
using ReSidFp;

namespace Checks;

internal static class AudioChecks
{
    private const int PalClock = 985_248;
    private const int SampleRate = 48_000;

    internal static void Run()
    {
        var chip = new Sid();
        Reject<InvalidOperationException>(() => chip.Clock(1, []));
        Reject<ArgumentOutOfRangeException>(() => chip.SetSamplingParameters(PalClock, (SamplingMethod)99, SampleRate));
        foreach (var method in Enum.GetValues<SamplingMethod>())
        {
            foreach (double invalid in new[] { 0, -1, double.NaN, double.PositiveInfinity })
            {
                Reject<ArgumentOutOfRangeException>(() => chip.SetSamplingParameters(invalid, method, SampleRate));
                if (method != SamplingMethod.None) // Raw output ignores the destination rate.
                    Reject<ArgumentOutOfRangeException>(() => chip.SetSamplingParameters(PalClock, method, invalid));
            }
            CheckBuffers(method);
            CheckAllocations(method);
        }
        CheckIndependentFilters();
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} from the SID audio API.");
    }

    // Fixed register patterns exercise noise, sync, pulse and filter feedback.
    private static Sid Create(SamplingMethod method, ChipModel model = ChipModel.Csg8580)
    {
        var chip = new Sid(model) { NoiseLevel = 0 };
        chip.SetSamplingParameters(PalClock, method, SampleRate);
        for (int v = 0; v < 3; v++)
        {
            chip.Write(7 * v + 1, (byte)(0x93 + 13 * v));
            chip.Write(7 * v + 3, 5);
            chip.Write(7 * v + 6, 0xf0);
            chip.Write(7 * v + 4, (byte)(v == 0 ? 0x81 : v == 1 ? 0x43 : 0x23));
        }
        chip.Write(0x16, 0x73);
        chip.Write(0x17, 0xa7);
        chip.Write(0x18, 0x1f);
        return chip;
    }

    private static void CheckBuffers(SamplingMethod method)
    {
        const int cycles = 32_771;
        Sid whole = Create(method), split = Create(method), fill = Create(method);
        int count = whole.GetOutputCount(cycles);
        var expected = new short[count];
        var actual = new short[count];
        if (count < 2 || whole.Clock(cycles, expected) != count || !expected.AsSpan().ContainsAnyExcept((short)0))
            throw new InvalidOperationException($"{method} returned an invalid sample count or silent output.");

        Reject<ArgumentOutOfRangeException>(() => split.Clock(-1, actual));
        Reject<ArgumentException>(() => split.Clock(cycles, actual.AsSpan(1)));
        if (actual.AsSpan().ContainsAnyExcept((short)0) || split.Clock(0, actual) != 0 || fill.Clock([]) != 0)
            throw new InvalidOperationException($"{method} modified an empty or rejected block.");

        // The last output may arrive before the last cycle of the requested block.
        // Keep split at the start so its count prediction can verify that boundary.
        int consumed = fill.Clock(actual.AsSpan(0, 1)) + fill.Clock(actual.AsSpan(1));
        if (consumed > cycles || consumed < 1 || split.GetOutputCount(consumed - 1) != count - 1
            || split.GetOutputCount(consumed) != count || fill.Clock(cycles - consumed, []) != 0
            || !actual.AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException($"{method} fixed-size and fixed-cycle rendering disagree.");

        actual.AsSpan().Clear();
        int written = 0;
        for (int pos = 0; pos < cycles;)
        {
            int block = Math.Min(1 + pos % 503, cycles - pos);
            int predicted = split.GetOutputCount(block);
            if (split.Clock(block, actual.AsSpan(written, predicted)) != predicted)
                throw new InvalidOperationException($"{method} count mismatch at cycle {pos}.");
            written += predicted;
            pos += block;
        }
        if (written != count || !actual.AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException($"{method} changed state on rejection or across block boundaries.");

        // Check the returned cycle count by continuing from the same boundary.
        if (whole.Clock(expected) != fill.Clock(actual) || !actual.AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException($"{method} reported the wrong elapsed time.");
    }

    private static void CheckIndependentFilters()
    {
        static Sid Make(int index)
        {
            var chip = Create(SamplingMethod.Decimate, ChipModel.Mos6581);
            chip.FilterRange6581 = 0.25 + 0.25 * index;
            chip.Capacitors6581 = (CapsType)index;
            return chip;
        }

        static short[] Probe(Sid chip)
        {
            var pcm = new short[64 * 32];
            for (int block = 0; block < 64; block++)
            {
                chip.Input((short)(block * 877 - 27_000));
                chip.Write(0x15, (byte)block);
                chip.Write(0x16, (byte)(block * 11));
                chip.Write(0x17, (byte)(block * 37));
                chip.Write(0x18, (byte)(0x1f | (block & 7) << 5));
                chip.Clock(pcm.AsSpan(block * 32, 32));
            }
            return pcm;
        }

        var expected = Enumerable.Range(0, 3).Select(i => Probe(Make(i))).ToArray();
        if (expected[0].AsSpan().SequenceEqual(expected[2]))
            throw new InvalidOperationException("The 6581 probe did not distinguish filter settings.");
        // Configure every instance before rendering to catch global state even on a single core.
        var chips = Enumerable.Range(0, 6).Select(i => Make(i % 3)).ToArray();
        Parallel.For(0, chips.Length, i =>
        {
            if (!Probe(chips[i]).AsSpan().SequenceEqual(expected[i % 3]))
                throw new InvalidOperationException($"6581 filter settings leaked into instance {i}.");
        });
    }

    private static void CheckAllocations(SamplingMethod method)
    {
        static void Exercise(Sid chip, Span<short> buffer)
        {
            for (int i = 0; i < 32; i++)
            {
                chip.Write(0x16, (byte)i);
                chip.Clock(buffer.Length, buffer);
                chip.Clock(buffer[..7]);
            }
        }

        Sid chip = Create(method);
        Span<short> buffer = stackalloc short[257];
        Exercise(chip, buffer);
        long start = GC.GetAllocatedBytesForCurrentThread();
        Exercise(chip, buffer);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        if (bytes != 0)
            throw new InvalidOperationException($"{method} audio loop allocated {bytes} bytes.");
    }
}
