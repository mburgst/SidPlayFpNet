// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ReSidFp;

namespace Checks;

internal static class StateChecks
{
    internal static void Run()
    {
        CheckBuffers();
        foreach (var model in Enum.GetValues<ChipModel>())
            foreach (var method in Enum.GetValues<SamplingMethod>())
                RoundTrip(model, method);
    }

    private static void CheckBuffers()
    {
        var sid = Prepare(ChipModel.Csg8580, SamplingMethod.Resample);
        if (sid.TrySetChipModel((ChipModel)9) || sid.TrySetCombinedWaveforms((CombinedWaveforms)9) ||
            sid.TrySetSamplingParameters(985248, (SamplingMethod)9, 48000))
            throw new InvalidOperationException("Accepted unknown reSIDfp configuration.");
        byte[] image = new byte[sid.StateSize + 1];
        image.AsSpan().Fill(0xcd);
        int size = sid.SaveState(image);
        if (size != 33384 || image[^1] != 0xcd || sid.SaveState(image.AsSpan(0, size - 1)) != 0 ||
            sid.RestoreState(image.AsSpan(0, size - 1)) || sid.RestoreState(image.AsSpan(0, 615)))
            throw new InvalidOperationException("Invalid snapshot length handling.");
        byte[] before = (byte[])image.Clone();
        foreach (int i in new[] { 4, 12, 16, 51, 159, 240, 258, 348, 384, 434, 480, 487, 503,
            568, 588, 592, 596, 600, 616, size - 1 })
        {
            image[i] ^= 0xff;
            if (i is 4 or 588 or 592 or 596 or 600) image[i + 3] |= 0x80;
            if (i == 503) image[i] = 0x40; // Invalid op-amp lookup index.
            try
            {
                sid.RestoreState(image);
                throw new InvalidOperationException($"Accepted invalid state at {i}.");
            }
            catch (InvalidDataException) { }
            sid.SaveState(image);
            if (!image.AsSpan().SequenceEqual(before))
                throw new InvalidOperationException("Invalid snapshot changed the active chip.");
        }
    }

    internal static void CompareNative(string? oracle)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int bytes = 0, samples = 0;
        foreach (var model in Enum.GetValues<ChipModel>())
        foreach (var method in Enum.GetValues<SamplingMethod>())
        {
            var source = Prepare(model, method);
            var image = new byte[source.StateSize];
            if (source.SaveState(image) != image.Length)
                throw new InvalidOperationException("Incomplete native state.");
            byte[] native = image;
            byte[]? expected = null;
            if (oracle != null)
            {
                var command = new StringBuilder($"K {(int)model} {(int)method} {Convert.ToHexString(image)}\n");
                string[] lines = ReferenceChecks.ReferenceOutput(oracle, command).Split('\n');
                native = Convert.FromHexString(lines[0]);
                int mismatch = image.AsSpan().CommonPrefixLength(native);
                if (mismatch != image.Length || native.Length != image.Length)
                    throw new InvalidOperationException($"State mismatch {model}/{method} at byte {mismatch}. " +
                        $"C++ {Convert.ToHexString(native.AsSpan(mismatch, Math.Min(8, native.Length - mismatch)))} " +
                        $"C# {Convert.ToHexString(image.AsSpan(mismatch, Math.Min(8, image.Length - mismatch)))}");
                expected = Convert.FromHexString(lines[1]);
            }
            var other = new Sid { NoiseLevel = 6 };
            if (!other.RestoreState(native) || other.NoiseLevel != 6 || other.Peek(0x19) != 0x35 ||
                other.Peek(0x1a) != 0xab || other.Peek(0) != 5 || other.Model != model)
                throw new InvalidOperationException("Native state did not restore configuration.");
            byte[] second = new byte[other.StateSize];
            other.SaveState(second);
            if (!native.AsSpan().SequenceEqual(second))
                throw new InvalidOperationException($"Re-export mismatch {model}/{method}.");
            var continuation = MemoryMarshal.AsBytes(Continue(other).AsSpan());
            if (expected != null && !continuation.SequenceEqual(expected))
                throw new InvalidOperationException($"Native continuation mismatch {model}/{method} at " +
                    $"sample {continuation.CommonPrefixLength(expected) / 2}.");
            hash.AppendData(native);
            hash.AppendData(continuation);
            bytes += native.Length;
            samples += continuation.Length / 2;
        }
        string digest = Convert.ToHexString(hash.GetHashAndReset());
        Console.WriteLine($"Native reSIDfp states: {bytes} bytes, {samples} continuation samples, {digest}");
        if (digest != "B3E2B23E01389AF7724574F1F94DED59BD5819765ABAA95F2038A9DAF6232E7B")
            throw new InvalidOperationException("Native save state fingerprint differs from the reference.");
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
        chip.Input(65536 - 9137); // The native filters narrow int to int16_t.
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
