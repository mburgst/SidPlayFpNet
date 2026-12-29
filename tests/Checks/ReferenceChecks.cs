// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ReSidFp;
using SidPlayFp;

namespace Checks;

/// <summary>
/// With --reference, compare each result against an external upstream build.
/// Without it, use the hashes of the same upstream responses, UTF-8 with LF.
/// </summary>
internal static class ReferenceChecks
{
    internal static void Run(string? oracle)
    {
        StateChecks.CompareNative(oracle);
        Check("waveform tables", Tables, oracle, "E97574D334369DCE0246D78E365B7D53AB13226A8ADCFCC0B612B72E0783677B");
        Check("digital SID reads", Registers, oracle, "2F70E42037F1B7476ED8A882B781B14CF2F04E7AF60A6FF2E2E465D8D85A51EE");
        Check("PSID/RSID headers", Headers, oracle, "F757F1080E75C6FFFE31E74A22751CF271E0B8DFB2A4359550ED6CBBC372B0A9");
    }

    private delegate void Probe(StringBuilder? commands, StringBuilder results);

    private static void Check(string name, Probe probe, string? oracle, string fingerprint)
    {
        StringBuilder? commands = oracle is null ? null : new();
        StringBuilder results = new();
        probe(commands, results);
        string managed = results.ToString();
        string expected = oracle is null ? managed : ReferenceOutput(oracle, commands!);
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
        int count = expected.AsSpan().Count('\n');
        Console.WriteLine($"{name}: {count} results, {digest}");
        if (managed != expected)
        {
            using var actualLines = new StringReader(managed);
            using var expectedLines = new StringReader(expected);
            for (int line = 1; ; line++)
            {
                string? actual = actualLines.ReadLine(), reference = expectedLines.ReadLine();
                if (actual != reference)
                    throw new InvalidOperationException($"{name} #{line}: C++ [{reference}], C# [{actual}].");
                if (actual is null)
                    throw new InvalidOperationException($"{name}: inconsistent line endings.");
            }
        }
        if (digest != fingerprint)
            throw new InvalidOperationException($"{name}: result differs from the pinned upstream baseline.");
    }

    internal static string ReferenceOutput(string path, StringBuilder commands)
    {
        var info = new ProcessStartInfo(Path.GetFullPath(path))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            CreateNoWindow = true
        };
        using var process = Process.Start(info) ?? throw new IOException("Cannot start test oracle.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        process.StandardInput.Write(commands.ToString());
        process.StandardInput.Close();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Oracle exited with {process.ExitCode}.");
        return output.GetAwaiter().GetResult().ReplaceLineEndings("\n");
    }

    private static void Tables(StringBuilder? commands, StringBuilder results)
    {
        commands?.Append("T\n");
        Dump(WaveformCalculator.WaveTable);
        foreach (var model in Enum.GetValues<ChipModel>())
            foreach (var strength in Enum.GetValues<CombinedWaveforms>())
                Dump(WaveformCalculator.GetPulldownTable(model, strength));

        void Dump(short[][] table)
        {
            foreach (var row in table)
                foreach (short entry in row)
                    results.Append(entry).Append('\n');
        }
    }

    private static void Registers(StringBuilder? commands, StringBuilder results)
    {
        uint state = 0xa59c8123;
        foreach (var model in Enum.GetValues<ChipModel>())
        foreach (var strength in Enum.GetValues<CombinedWaveforms>())
        {
            var chip = new DigitalSid(model) { WaveformStrength = strength };
            commands?.Append($"N M {(int)model} F {(int)strength}\n");

            // Probe both sides of each data bus expiry, with and without a destructive read.
            int ttl = model == ChipModel.Mos6581 ? 0x1d00 : 0xa2000;
            Write(0x18, 123);
            Advance(ttl - 1);
            Advance(1);
            chip.SetPaddle(19, 232);
            commands?.Append("U 19 232 R 25 R 26 R 3\n");
            Result(chip.Read(25));
            Result(chip.Read(26));
            Result(chip.Read(3));
            Advance(ttl / 2 - 1);
            Advance(1);

            for (int i = 0; i < 21; i++)
                Write(i, (byte)(0x1b + 29 * i));
            Write(19, 0x01);
            Write(20, 0x32);
            Write(11, 0x23);
            Write(4, 0x17);
            // Exercise every control byte. Observe consecutive cycles around changes.
            for (int control = 0; control <= 255; control++)
            {
                Write(18, (byte)control);
                Advance(0);
                Advance(1);
                Advance(1);
                Advance(1);
                Advance(251);
            }
            chip.Reset();
            chip.StrongPulseSaw = true;
            commands?.Append("Z B 1\n");
            Write(14, 0xdb);
            Write(15, 0x9a);
            Write(18, 0x61);
            for (int phase = 0; phase < 4096; phase++)
            {
                if (phase == 2048)
                {
                    chip.Model = model == ChipModel.Mos6581 ? ChipModel.Csg8580 : ChipModel.Mos6581;
                    chip.WaveformStrength = CombinedWaveforms.Average;
                    commands?.Append($"M {(int)chip.Model} F 0\n");
                }
                // A fixed sequence is stable across runtime versions.
                state = unchecked(state * 1664525u + 1013904223u);
                Write((int)(state >> 16) % 25, (byte)(state >> 24));
                Advance((int)(state & 511), phase >= 3072);
                if (phase % 32 == 0)
                {
                    int offset = 0x19 + phase / 32 % 4;
                    commands?.Append($"R {offset}\n");
                    Result(chip.Read(offset));
                }
            }

            void Write(int reg, byte data)
            {
                commands?.Append($"W {reg} {data}\n");
                chip.Write(reg, data);
            }

            void Advance(int cycles, bool silent = false)
            {
                commands?.Append($"{(silent ? 'S' : 'C')} {cycles} P 27 P 28 P 0\n");
                if (silent) chip.ClockSilent(cycles);
                else chip.ClockDigital(cycles);
                Result(chip.Peek(0x1b));
                Result(chip.Peek(0x1c));
                Result(chip.Peek(0));
            }

            void Result(byte value) => results.Append(value).Append('\n');
        }
    }

    private static void Headers(StringBuilder? commands, StringBuilder results)
    {
        // Fully synthetic files. Never pass arbitrary input to the native test process.
        for (int rsid = 0; rsid <= 1; rsid++)
        for (int version = 1 + rsid; version <= 5; version++)
        for (int i = 0; i < (version == 5 ? 256 : 32); i++)
        {
            int header = version == 1 ? 118 : 124;
            byte[] data = new byte[header + 32];
            (rsid == 1 ? "RSID"u8 : "PSID"u8).CopyTo(data);
            data[5] = (byte)version;
            data[7] = (byte)header;
            data[15] = (byte)(i % 3 == 0 ? 37 : 2);
            data[17] = (byte)(i % 4);
            if (rsid == 0)
            {
                data[18] = 0x80;
                data[21] = 0x52;
                if (i % 2 == 0) data[8] = 0x20;
            }
            "Test"u8.CopyTo(data.AsSpan(22));
            "Author"u8.CopyTo(data.AsSpan(54));
            "Year"u8.CopyTo(data.AsSpan(86));
            if (version >= 2)
            {
                int flags = ((i * 38) & 0x3fe) | ((i & 1) << 1);
                if (version == 5) flags |= (i & 3) << 10;
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(118), (ushort)flags);
                data[122] = version == 5 ? (byte)i : (byte)(0x40 + i);
                data[123] = version == 5 ? (byte)0 : (byte)(0xe0 + i);
            }
            data[header + 1] = 0x10;
            data[^7] = 0x27;
            data[^3] = 0x36;
            commands?.Append($"I {Convert.ToHexString(data)}\n");
            SidTune tune;
            try { tune = SidTune.Parse(data); }
            catch (InvalidDataException) { results.Append("-\n"); continue; }
            results.Append($"{tune.LoadAddress} {tune.InitAddress} {tune.PlayAddress} {tune.Songs} {tune.StartSong} ");
            results.Append($"{tune.RelocStartPage} {tune.RelocPages} {(tune.FixLoad ? 1 : 0)} {(tune.FmOpl ? 1 : 0)} ");
            results.Append($"{(tune.HasPanning ? 1 : 0)} {(int)tune.PanLayout} {(int)tune.PanMode} ");
            results.Append($"{(int)tune.Compatibility} {(int)tune.Clock} {tune.C64Data.Length} {tune.Chips.Count}");
            foreach (var chip in tune.Chips)
                results.Append($" {chip.Address} {(int)chip.Model} {(int)chip.Pan}");
            for (int song = 1; song <= tune.Songs; song++)
                results.Append($" {(int)tune.GetSongSpeed(song)} {tune.GetSongLength(song)}");
            results.Append($"|{tune.Title}|{tune.Author}|{tune.Released}\n");
        }
    }
}
