// SPDX-License-Identifier: GPL-2.0-or-later
// 2026-12-29: Managed checks for the libresidfp 1.3.1 resampler port.

using ReSidFp;

namespace Checks;

internal static class ResamplerChecks
{
    private const double Pal = 985248.4;

    internal static void Run()
    {
        PassThrough();
        Interpolation();
        SincImpulse();
        foreach (SamplingMethod method in Enum.GetValues<SamplingMethod>())
        {
            CheckBlocks(Pal, method, 8_000);
            CheckBlocks(Pal, method, 44_000);
            CheckBlocks(Pal, method, 44_100);
            CheckBlocks(Pal, method, 48_000);
            CheckBlocks(1022730, method, 96_000);
            CheckBlocks(1022730, method, 192_000);
        }
        InvalidParameters();
    }

    private static void Equal(int expected, int actual, string label)
    {
        if (expected != actual)
            throw new InvalidOperationException($"{label}: expected {expected}, got {actual}");
    }

    private static void PassThrough()
    {
        var raw = Resampler.Create(Pal, SamplingMethod.None, 48_000);
        Equal(int.MaxValue, raw.GetOutputCount(int.MaxValue), "raw count");
        foreach (int value in new[] { int.MinValue, 0, int.MaxValue })
        {
            if (!raw.Input(value))
                throw new InvalidOperationException("The raw path dropped a sample.");
            Equal(value, raw.Output(), "raw value");
        }
    }

    private static void Interpolation()
    {
        // A 2.5-cycle interval alternates integral and half-cycle phases.
        // The negative midpoint must round down, as in the arithmetic shift.
        var decimator = Resampler.Create(5, SamplingMethod.Decimate, 2);
        ReadOnlySpan<int> input = [100, -11, -18, 123, 44, 10];
        ReadOnlySpan<int> expected = [0, -15, 44];
        int index = 0;
        foreach (int sample in input)
        {
            if (decimator.Input(sample))
                Equal(expected[index++], decimator.Output(), "linear interpolation");
        }
        Equal(expected.Length, index, "linear count");
    }

    private static void SincImpulse()
    {
        // The first impulse crosses both FIR stages, including their fractional delays.
        var resampler = Resampler.Create(Pal, SamplingMethod.Resample, 48_000);
        ReadOnlySpan<int> expected =
        [
            0, 0, 0, 0, 0, 0, -1, 1, -3, 4, -7, 11, -16, 23, -33, 45, -63, 88, -125,
            189, -334, 1054, 970, -324, 185, -123, 86, -62, 45, -32, 23, -16, 11, -7, 4, -3, 1, -1
        ];
        int index = 0;
        for (int i = 0; i < 1080; i++)
        {
            if (!resampler.Input(i == 0 ? 32767 : 0))
                continue;
            Equal(index < expected.Length ? expected[index] : 0, resampler.Output(), "sinc impulse");
            index++;
        }
        Equal(53, index, "impulse output count");
    }

    private static void CheckBlocks(double clock, SamplingMethod method, int rate)
    {
        var resampler = Resampler.Create(clock, method, rate);
        if (clock == Pal && rate == 48_000)
        {
            int maximum = method switch
            {
                SamplingMethod.Decimate => 104_625_714,
                SamplingMethod.Resample => 104_645_377,
                _ => int.MaxValue
            };
            Equal(maximum, resampler.GetOutputCount(int.MaxValue), "large count");
        }

        // Probe nonzero offsets on each side of the mirrored ring's wrap point.
        ReadOnlySpan<int> sizes = [0, 1, 0, 1, 2, 13, 31, 96, 1023, 2048, 2049, 13, 91, 4097, 65536];
        foreach (int size in sizes)
        {
            int predicted = resampler.GetOutputCount(size);
            Equal(predicted, resampler.GetOutputCount(size), "count preserves phase");
            int actual = 0;
            for (int i = 0; i < size; i++)
                if (resampler.Input(unchecked((i * 160483 & 0x1ffff) - 65536)))
                    actual++;
            Equal(predicted, actual, "block output count");
        }

        // Compare with a fresh instance even when the ring cursors differ.
        resampler.Reset();
        Equal(0, resampler.Output(), "reset clears the output latch");
        var fresh = Resampler.Create(clock, method, rate);
        for (int i = 0; i < 6000; i++)
        {
            int value = unchecked(i * 1519057);
            if (resampler.Input(value) != fresh.Input(value))
                throw new InvalidOperationException("Resampler phase survived reset.");
            Equal(fresh.Output(), resampler.Output(), "reset clears history");
        }
    }

    private static void InvalidParameters()
    {
        Reject(() => Resampler.Create(Pal, (SamplingMethod)42, 48_000));
        Reject(() => Resampler.Create(Pal, SamplingMethod.Decimate, double.NaN));
        Reject(() => Resampler.Create(Pal, SamplingMethod.Resample, 0));
        Reject(() => Resampler.Create(Pal, SamplingMethod.Resample, 1));
        Reject(() => Resampler.Create(Pal, SamplingMethod.Resample, 384_000));
        Reject(() => Resampler.Create(Pal, SamplingMethod.Decimate, 48_000).GetOutputCount(-1));

        static void Reject(Action action)
        {
            try { action(); }
            catch (ArgumentOutOfRangeException) { return; }
            throw new InvalidOperationException("Invalid resampler parameters were accepted.");
        }
    }
}
