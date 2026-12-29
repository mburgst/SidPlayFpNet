// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SidPlayFp;
using SidPlayFp.SidLite;

namespace Checks;

/// <summary>Compare synthetic SIDLite traffic with the native v3.3.0 test oracle.</summary>
internal static class SidLiteChecks
{
    private const string Fingerprint = "DDD5BC7E4813CCF4014E0D8568C0848BA711989E9AFFBB5ED21F74957A4ED534";

    internal static void Run() => Run(null);

    internal static void Run(string? exe)
    {
        BufferBoundaries();
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
        var probe = new Probe(writer, exe != null);
        probe.Exercise();
        byte[] managed = data.ToArray();
        byte[] reference = exe == null ? managed : Query(exe, probe.Commands.ToString());
        string digest = Convert.ToHexString(SHA256.HashData(reference));
        Console.WriteLine($"SIDLite: {probe.Cycles} cycles, {probe.Samples} samples, {probe.Blocks} blocks, {digest}");
        if (!managed.AsSpan().SequenceEqual(reference))
            probe.ReportMismatch(managed, reference);
        if (digest != Fingerprint)
            throw new InvalidOperationException("SIDLite results differ from the libsidplayfp 3.3.0 baseline.");
    }

    private static void BufferBoundaries()
    {
        var chip = new SidLiteChip();
        if (chip.Clock(0, []) != 0 || chip.GetOutputCount(0) != 0)
            throw new InvalidOperationException("An empty SIDLite block emitted samples.");
        Reject<InvalidOperationException>(() => chip.Clock(1, []));
        Reject<ArgumentOutOfRangeException>(() => chip.GetOutputCount(-1));
        Reject<ArgumentOutOfRangeException>(() => chip.Write(32, 0));
        foreach (int clock in new[] { -1, 0, 1, int.MaxValue })
            if (chip.SetSamplingParameters(clock, 44100))
                throw new InvalidOperationException($"SIDLite accepted an unusable clock: {clock}.");

        var control = new SidLiteChip();
        foreach (var target in new[] { chip, control })
        {
            target.SetSamplingParameters(985248, 44100);
            target.Write(24, 15);
        }
        int size = chip.GetOutputCount(8192);
        var actual = new short[size];
        var expected = new short[size];
        Reject<ArgumentException>(() => chip.Clock(8192, actual.AsSpan(0, size - 1)));
        if (chip.Clock(8192, actual) != size || control.Clock(8192, expected) != size ||
            !actual.AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException("A short SIDLite buffer changed the subsequent output.");

        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected SIDLite to throw {typeof(T).Name}.");
        }
    }

    private sealed class Probe(BinaryWriter writer, bool live)
    {
        private readonly SidLiteChip chip = new();
        private readonly short[] pcm = new short[16384];
        private readonly List<(int Offset, int Count, string Name)> records = [];
        internal StringBuilder Commands { get; } = new();
        internal long Cycles { get; private set; }
        internal int Samples { get; private set; }
        internal int Blocks { get; private set; }

        private void Configure(int clock, int rate)
        {
            if (live)
            {
                Commands.Append($"P {clock} {rate}\n");
                records.Add(((int)writer.BaseStream.Position, -1, $"configure {clock}/{rate}"));
            }
            bool valid = chip.SetSamplingParameters(clock, rate);
            if (valid != (rate is >= 8000 and <= 48000))
                throw new InvalidOperationException($"Unexpected SIDLite rate validation for {rate} Hz.");
            writer.Write(valid);
        }

        private void Model(SidModel model)
        {
            if (live) Commands.Append(model == SidModel.Mos6581 ? "M 0\n" : "M 1\n");
            chip.Model = model;
        }

        private void Digi(bool real)
        {
            if (live) Commands.Append(real ? "D 1\n" : "D 0\n");
            chip.RealSidMode = real;
        }

        private void Reset()
        {
            if (live) Commands.Append("Z\n");
            chip.Reset();
        }

        private void Write(int reg, int value)
        {
            byte data = unchecked((byte)value);
            if (live) Commands.Append($"W {reg} {data}\n");
            chip.Write(reg, data);
        }

        private void Pair(int reg, int value)
        {
            Write(reg, value);
            Write(reg + 1, value >> 8);
        }

        private void Clock(int cycles, string name)
        {
            if (live) Commands.Append($"C {cycles}\n");
            int count = chip.GetOutputCount(cycles);
            if (count < 0 || count >= pcm.Length)
                throw new InvalidOperationException($"Bad SIDLite output size at {name}: {count}.");
            pcm[count] = 12345;
            int actual = chip.Clock(cycles, pcm.AsSpan(0, count));
            if (count != actual || pcm[count] != 12345)
                throw new InvalidOperationException($"SIDLite block size at {name}: {actual}, predicted {count}.");
            if (live)
                records.Add(((int)writer.BaseStream.Position, count, $"{Blocks} {chip.Model} {name}"));
            writer.Write(count);
            for (int i = 0; i < count; ++i)
                writer.Write(pcm[i]);
            writer.Write(chip.Level);
            for (int addr = 0; addr < 32; ++addr)
                writer.Write(chip.Read(addr));
            Cycles += cycles;
            Samples += count;
            ++Blocks;
        }

        internal void Exercise()
        {
            if (chip.Model != SidModel.Mos8580 || !chip.RealSidMode)
                throw new InvalidOperationException("Wrong SIDLite power-on settings.");
            Configure(985248, 44100);
            Clock(0, "power on");
            Clock(257, "idle");

            // The upstream builder truncates the CPU frequency after conversion to float.
            int[] clocks = [(int)(float)(4433618.75 * 4 / 18), (int)(float)(3579545.455 * 4 / 14)];
            foreach (SidModel model in new[] { SidModel.Mos6581, SidModel.Mos8580 })
            foreach (int clock in clocks)
            foreach (int rate in new[] { 8000, 8001, 11025, 22050, 32000, 44100, 47999, 48000 })
            foreach (bool real in new[] { true, false })
            {
                Model(model);
                Digi(real);
                Configure(clock, rate);
                Reset();
                Clock(0, "reset latches");
                DriveVoices();
                Waveforms();
                Routing();
                Write(0x12, 0x20);
                Clock(0x8001, "release and rate-counter wrap");
            }
            SweepCutoff();
            RateChanges();
        }

        private void DriveVoices()
        {
            // Fixed, unrelated phase increments. No tune or ROM data.
            for (int voice = 0; voice < 3; ++voice)
            {
                int reg = voice * 7;
                Pair(reg, 0x1b37 + 0x71a1 * voice);
                Pair(reg + 2, 0x004 + 0x7fa * voice);
                Write(reg + 5, voice * 3);
                Write(reg + 6, 0xf0 - voice * 0x20);
                Write(reg + 4, (0x10 << voice) | 1);
            }
            Write(0x18, 15);
            // Preserve block boundaries. ADSR consumes chunks of up to seven cycles.
            foreach (int cycles in new[] { 0, 1, 6, 7, 8, 13, 14, 15, 20, 21, 22, 23, 127, 255, 511, 65537 })
                Clock(cycles, "attack and fractional carry");
        }

        private void Waveforms()
        {
            // Include the floating DAC, combined noise writeback, TEST, ring and sync.
            for (int waveform = 0; waveform < 16; ++waveform)
            {
                int control = (waveform << 4) | 1;
                Write(4, control | 6);
                Write(11, 0x17);
                Write(18, control | 8);
                Clock(179, "test bit");
                Write(18, control | 6);
                Clock(1031, "waveform and modulation");
            }
            Write(18, 0x41);
            foreach (int width in new[] { 0, 1, 7, 8, 0x7ff, 0x800, 0xffe, 0xfff })
            {
                Pair(16, width);
                Pair(14, width < 8 ? width : 0xffff);
                Clock(997, "pulse width limits");
            }
            Write(18, 0x01);
            Write(15, 0xa5);
            Clock(253, "frequency high as DAC");
            Write(18, 0x11);
            Clock(397, "carrier suppression");
        }

        private void Routing()
        {
            Write(4, 0x21);
            Write(11, 0x41);
            Write(18, 0x81);
            for (int i = 0; i < 16; ++i)
            {
                Write(21, i);
                Write(22, i * 17);
                Write(23, i * 17);
                Write(24, (i << 4) | (15 - i));
                Clock(1039, "resonance, routing, volume and voice 3 off");
            }
        }

        private void SweepCutoff()
        {
            Configure(985248, 48000);
            Digi(false);
            foreach (var model in new[] { SidModel.Mos6581, SidModel.Mos8580 })
            {
                Model(model);
                Reset();
                DriveVoices();
                Write(23, 0xf7);
                Write(24, 0x7f);
                for (int cutoff = 0; cutoff < 2048; ++cutoff)
                {
                    Write(21, cutoff & 7);
                    Write(22, cutoff >> 3);
                    Clock(83, "all cutoff codes");
                }
            }
        }

        private void RateChanges()
        {
            // Invalid rates leave the previous sampling configuration intact.
            foreach (int rate in new[] { 0, 7999, 48001, 65535, 8000, 48000, 44100 })
            {
                Configure(1022727, rate);
                Clock(0, "rate change");
                Clock(1, "fractional remainder");
                Clock(122, "rate transition");
            }
            uint random = 0x65268580;
            for (int i = 0; i < 2048; ++i)
            {
                random = unchecked(random * 1664525u + 1013904223u);
                Write((int)(random >> 27), (int)((random >> 8) & 255));
                if (i == 512) Model(SidModel.Mos6581);
                if (i == 1024) Digi(true);
                if (i == 1536) Reset();
                Clock((int)(random & 1023), "register traffic");
            }
        }

        internal void ReportMismatch(byte[] managed, byte[] native)
        {
            int offset = 0;
            while (offset < Math.Min(managed.Length, native.Length) && managed[offset] == native[offset])
                ++offset;
            var record = records.Last(r => r.Offset <= offset);
            int index = offset - record.Offset;
            string field = record.Count < 0 ? "status" : index < 4 ? "count"
                : index < 4 + 2 * record.Count ? $"sample {(index - 4) / 2}"
                : index < 8 + 2 * record.Count ? "level" : $"register {index - 8 - 2 * record.Count}";
            string Value(byte[] data) => offset < data.Length ? data[offset].ToString("X2") : "EOF";
            throw new InvalidOperationException($"SIDLite {record.Name}, {field}, byte {offset}: C++ {Value(native)}, C# {Value(managed)}.");
        }
    }

    private static byte[] Query(string oracle, string input)
    {
        var info = new ProcessStartInfo(Path.GetFullPath(oracle))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            CreateNoWindow = true
        };
        using var process = Process.Start(info) ?? throw new IOException("Cannot start SIDLite oracle.");
        using var output = new MemoryStream();
        Task copy = process.StandardOutput.BaseStream.CopyToAsync(output);
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        process.WaitForExit();
        copy.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new IOException($"SIDLite oracle exited with {process.ExitCode}.");
        return output.ToArray();
    }
}
