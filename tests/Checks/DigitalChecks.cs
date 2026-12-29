// SPDX-License-Identifier: GPL-2.0-or-later
using ReSidFp;

namespace Checks;

internal static class DigitalChecks
{
    internal static void Run()
    {
        var chip = new DigitalSid { StrongPulseSaw = true };
        chip.Reset();
        if (chip.StrongPulseSaw || chip.Peek(0) != 0)
            throw new InvalidOperationException("Reset left stale state.");

        Reject(() => chip.ClockDigital(-1));
        Reject(() => chip.ClockSilent(-1));
        Reject(() => chip.Model = (ChipModel)100);
        Reject(() => chip.WaveformStrength = (CombinedWaveforms)100);
        if (chip.Model != ChipModel.Csg8580 || chip.WaveformStrength != CombinedWaveforms.Average)
            throw new InvalidOperationException("Failed configuration changed the chip.");

        // Test the first concurrent use of the shared tables as well as running
        // oscillators on independent chips with different configurations.
        var parallel = new byte[24][];
        Parallel.For(0, parallel.Length, i => parallel[i] = Observe(i % 6, 13));
        for (int i = 0; i < parallel.Length; i++)
            if (!parallel[i].AsSpan().SequenceEqual(Observe(i % 6, 257)))
                throw new InvalidOperationException($"Clock splitting or instance isolation failed for chip {i}.");

        // The steady-state register path must be usable in an audio callback.
        Exercise(chip);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Exercise(chip);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        if (bytes != 0)
            throw new InvalidOperationException($"Register loop allocated {bytes} bytes.");
    }

    private static void Reject(Action operation)
    {
        try { operation(); }
        catch (ArgumentOutOfRangeException) { return; }
        throw new InvalidOperationException("An invalid chip parameter was accepted.");
    }

    private static byte[] Observe(int index, int chunk)
    {
        var chip = new DigitalSid((ChipModel)(index / 3)) { WaveformStrength = (CombinedWaveforms)(index % 3) };
        chip.Write(8, 0x7f);
        chip.Write(15, 0xea);
        chip.Write(18, 0x77);
        byte[] trace = new byte[256];
        for (int i = 0; i < trace.Length; i++)
        {
            for (int cycles = 257; cycles > 0; cycles -= chunk)
                chip.ClockDigital(Math.Min(chunk, cycles));
            trace[i] = chip.Peek(0x1b);
        }
        return trace;
    }

    private static void Exercise(DigitalSid chip)
    {
        for (int i = 0; i < 2048; i++)
        {
            chip.Write(i % 25, (byte)i);
            chip.ClockDigital(31);
            chip.Read(0x1b);
        }
    }
}
