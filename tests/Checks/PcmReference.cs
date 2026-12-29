// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ReSidFp;

namespace Checks;

/// <summary>Drive the managed chip and the native test process with identical register traffic.</summary>
internal sealed class PcmReference
{
    private const string Fingerprint = "9D3629D0C2838E145363C5C249E08D296856532101F64A6C8B6CAFDF3A4A54B2";
    private readonly StringBuilder commands = new();
    private readonly MemoryStream data = new();
    private readonly List<Block> blocks = [];
    private readonly short[] buffer = new short[65536];
    private readonly record struct Block(string Label, int Offset, int Size, int SampleCount);
    private int sampleCount;
    private long cycleCount;

    internal static void Run(string? oracle)
    {
        var probe = new PcmReference();
        probe.Components();
        foreach (var model in Enum.GetValues<ChipModel>())
        foreach (double clock in new[] { 985248.0, 1022730.0 })
        {
            probe.Render(model, clock, SamplingMethod.None, 48000);
            foreach (var method in new[] { SamplingMethod.Decimate, SamplingMethod.Resample })
                foreach (int rate in new[] { 8000, 32000, 44100, 48000, 96000, 192000 })
                    probe.Render(model, clock, method, rate);
        }
        // libsidplayfp 3.3.0 c64::getCpuFreq and Player::sidParams pass
        // the PAL-B, NTSC-M, PAL-N and PAL-M clock through a float first.
        foreach (var model in Enum.GetValues<ChipModel>())
        foreach (float clock in new[] { (float)(4433618.75 * 4 / 18), (float)(3579545.455 * 4 / 14),
                                        (float)(3582056.25 * 4 / 14), (float)(3575611.49 * 4 / 14) })
        foreach (var method in new[] { SamplingMethod.Decimate, SamplingMethod.Resample })
        foreach (int rate in new[] { 44100, 48000 })
            probe.Render(model, clock, method, rate);
        byte[] managed = probe.data.ToArray();
        byte[] expected = oracle is null ? managed : probe.Native(oracle);
        string digest = Convert.ToHexString(SHA256.HashData(expected));
        Console.WriteLine($"Audio: {probe.cycleCount} cycles, {probe.sampleCount} PCM samples, {digest}");
        if (!managed.AsSpan().SequenceEqual(expected))
            probe.ReportMismatch(managed, expected);
        if (Fingerprint != digest)
            throw new InvalidOperationException("PCM data differs from the native baseline.");
    }

    private void Components()
    {
        commands.Append("D\n");
        using var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
        foreach (var model in Enum.GetValues<ChipModel>())
        foreach (int bits in new[] { 8, 11, 12 })
        foreach (double leakage in new[] { 0.0, 0.375, 1.0 })
        {
            int offset = (int)data.Position;
            var dac = new Dac(bits);
            dac.KinkedDac(model, leakage);
            for (int input = 0; input < 1 << bits; input++)
                writer.Write(dac.GetOutput(input, bits == 12 && model == ChipModel.Mos6581));
            blocks.Add(new($"DAC {model} {bits} bits leakage {leakage}", offset, (int)data.Position - offset, -1));
        }
        int start = (int)data.Position;
        for (int input = -81920; input <= 81920; input++)
            writer.Write(OutputStage.SoftClip(input));
        blocks.Add(new("Limiter", start, (int)data.Position - start, -1));
    }

    private void Render(ChipModel model, double clock, SamplingMethod method, int rate)
    {
        string label = $"{model} {clock} Hz {method} {rate}";
        using var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
        var chip = new Sid(model);
        chip.SetSamplingParameters(clock, method, rate);
        commands.Append($"N M {(int)model} P {clock:R} {(int)method} {rate}\n");

        void Register(int offset, int value)
        {
            commands.Append($"W {offset} {(byte)value}\n");
            chip.Write(offset, (byte)value);
        }

        void Block(int amount, string phase, bool fill = false)
        {
            int start = (int)data.Position;
            commands.Append($"{(fill ? 'S' : 'T')} {amount}\n");
            int length = fill ? amount : chip.GetOutputCount(amount);
            Span<short> pcm = buffer.AsSpan(0, length);
            int result = fill ? chip.Clock(pcm) : chip.Clock(amount, pcm);
            if (!fill && result != length) throw new InvalidOperationException($"Unexpected count in {label}.");
            writer.Write(result);
            foreach (short sample in pcm)
                writer.Write(sample);
            writer.Write(chip.Peek(0));
            writer.Write(chip.Peek(0x1b));
            writer.Write(chip.Peek(0x1c));
            blocks.Add(new($"{label} {phase}", start, (int)data.Position - start, length));
            sampleCount += length;
            cycleCount += fill ? result : amount;
        }

        // Synthetic register and EXT IN stimuli, independent of any tune or ROM.
        Block(1, "power-on");
        Block(2, "fractional phase");
        Register(24, 15);
        for (int voice = 0; voice < 3; voice++)
        {
            int address = 7 * voice;
            Register(address, 43 + voice * 31);
            Register(address + 1, 123 + voice * 49);
            Register(address + 2, 0x5a);
            Register(address + 3, 5 + voice);
            Register(address + 5, 0x02);
            Register(address + 6, 0xb1);
            Register(address + 4, voice == 0 ? 0x21 : voice == 1 ? 0x17 : 0x81);
        }
        Block(16385, "dry");
        chip.NoiseLevel = 0;
        commands.Append("L 0\n");
        for (int i = 0; i < 64; i++)
        {
            if (i % 16 == 0)
            {
                int n = i / 16;
                chip.Capacitors6581 = (CapsType)(n % 3);
                chip.FilterCurve6581 = n / 3.0;
                chip.FilterCurve8580 = 1.0 - n / 3.0;
                chip.FilterRange6581 = n / 3.0;
                chip.DcBlockerResistance = n / 3.0;
                commands.Append($"K {n % 3} C {chip.FilterCurve6581:R} H {chip.FilterCurve8580:R} ");
                commands.Append($"R {chip.FilterRange6581:R} X {chip.DcBlockerResistance:R}\n");
            }
            short input = unchecked((short)(i * 3331 - 32768));
            chip.Input(input);
            commands.Append($"I {input}\n");
            Register(21, i);
            Register(22, i * 37);
            Register(23, i * 29);
            Register(24, ((i * 11 & 15) << 4) | (15 - i % 5));
            Register(18, ((i % 16) << 4) | (i % 8));
            Block(257 + 19 * i, $"routing {i}");
        }

        chip.DacLeakage = 0.375;
        chip.Offset6581 = 0.25;
        chip.StrongPulseSaw = true;
        chip.WaveformStrength = CombinedWaveforms.Strong;
        chip.NoiseLevel = 8;
        commands.Append("A 0.375 O 0.25 B 1 F 2 L 8\n");
        Register(4, 0x61);
        Register(23, 0xf7);
        Register(24, 0x1f);
        Block(257, "fill", fill: true);
        Block(32003, "feedback");
        chip.FilterEnabled = false;
        commands.Append("E 0\n");
        Register(24, 0x7f);
        Block(3121, "bypass");
        chip.FilterEnabled = true;
        commands.Append("E 1\n");
        Block(1, "enable");
        chip.Reset();
        commands.Append("Z\n");
        Register(24, 0x4f);
        Register(23, 0xac);
        Block(8191, "reset");
        chip.Model = model == ChipModel.Mos6581 ? ChipModel.Csg8580 : ChipModel.Mos6581;
        commands.Append($"M {(int)chip.Model}\n");
        Block(113, "model switch", fill: true);

        if (rate == 48000 && method != SamplingMethod.None)
        {
            // Exercise a live sample-rate change and several seconds of filter history.
            chip.SetSamplingParameters(clock, method, 44100);
            commands.Append($"P {clock:R} {(int)method} 44100\n");
            Register(4, 0x41);
            Register(1, 0xb7);
            Register(6, 0xf0);
            Register(23, 0xf9);
            Register(24, 0x3f);
            for (int i = 0; i < 32; i++)
            {
                Register(22, i * 47);
                Block(65521, $"long run {i}");
            }
        }
    }

    private byte[] Native(string path)
    {
        var info = new ProcessStartInfo(Path.GetFullPath(path), "--pcm")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            CreateNoWindow = true
        };
        using var process = Process.Start(info) ?? throw new IOException("Cannot start PCM oracle.");
        using var bytes = new MemoryStream();
        Task read = process.StandardOutput.BaseStream.CopyToAsync(bytes);
        process.StandardInput.Write(commands.ToString());
        process.StandardInput.Close();
        process.WaitForExit();
        read.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"PCM oracle exited with {process.ExitCode}.");
        return bytes.ToArray();
    }

    private void ReportMismatch(byte[] managed, byte[] native)
    {
        int mismatches = 0;
        foreach (var block in blocks)
        {
            if (block.Offset + block.Size > native.Length)
                throw new InvalidOperationException($"Native stream truncated at {block.Label}.");
            var left = managed.AsSpan(block.Offset, block.Size);
            var right = native.AsSpan(block.Offset, block.Size);
            int index = left.CommonPrefixLength(right);
            if (index == block.Size) continue;
            if (++mismatches > 8) continue;
            if (block.SampleCount >= 0 && index >= 4 && index < block.Size - 3)
            {
                int pos = index & ~1;
                Console.Error.WriteLine($"{block.Label} sample {(pos - 4) / 2}: " +
                    $"C# {BinaryPrimitives.ReadInt16LittleEndian(left[pos..])}, C++ {BinaryPrimitives.ReadInt16LittleEndian(right[pos..])}");
            }
            else
                Console.Error.WriteLine($"{block.Label} byte {index}: C# {left[index]}, C++ {right[index]}");
        }
        throw new InvalidOperationException($"{mismatches} mismatching blocks. Bytes: C# {managed.Length}, C++ {native.Length}.");
    }
}
