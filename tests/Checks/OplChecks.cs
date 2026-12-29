// SPDX-License-Identifier: GPL-2.0-or-later
// Synthetic operator, timer and converter probes for libsidplayfp 3.3.0's emu8950.
using System.Diagnostics;
using System.Security.Cryptography;
using SidPlayFp.Opl;

namespace Checks;

internal static class OplChecks
{
    internal static void Run() => Run(null);

    internal static void Run(string? exe)
    {
        // SHA-256 of tools/opl-reference.cpp's binary responses to each script.
        Check(OplModel.Ym3526, "54243C35DE57FA65E9C025456409052666A00DA353AFA0E90BFAE0CF8C7D03C0", exe);
        Check(OplModel.Ym3812, "95711B1921B1E3A729D6C6462F3883823F09FF32B762FDB19A0204BAAF747B14", exe);
        Check(OplModel.Y8950, "2F3224ACFB7C04AEFF93FE946B2901F87F9A49E29D5F13DE66C7E12449575BFD", exe);
        Converter(exe);
    }

    private static void Converter(string? exe)
    {
        List<Op> script = [new('N', 2, 48000), new('Q', 255)];
        // After re-selecting Y8950 the decoder level, address high bytes and
        // delta low byte start at zero even though the OPL remembers them.
        script.AddRange([new('C', 0), new('D', 0, 0, 51), new('W', 10, 1),
            new('W', 12, 1), new('W', 16, 255), new('W', 18, 245), new('C', 0),
            new('W', 9, 0), new('W', 11, 12), new('W', 17, 103),
            new('W', 7, 0x90), new('A', 113), new('W', 18, 168), new('B', 510),
            new('X'), new('C', 0), new('L'), new('A', 178)]);
        foreach (var (input, output, channels) in new[] {
            (3579545, 8000, 1), (3579545, 44100, 2), (3579545, 96000, 3),
            (3456000, 48000, 2), (3579545, 49717, 1) })
        {
            script.Add(new('V', input, output, channels));
            for (int i = 0; i < 2048; i++)
            {
                if (i == 941) script.Add(new('Z'));
                int ch = i % channels;
                script.Add(new('J', ch, unchecked((short)(i * 19753 + 127))));
                if ((i & 3) != 0) script.Add(new('G', ch));
                if (i % 7 == 0) script.Add(new('G', (ch + 1) % channels));
            }
        }
        var actual = Replay(script);
        var expected = exe == null ? actual : Native(exe, script);
        string hash = Convert.ToHexString(SHA256.HashData(expected));
        if (hash != "D6974028D67F0C9F5AFA1B3F9FAD010C7BA821A9458D2BC186EF8D2D7B541DB0" ||
            !actual.AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException($"OPL converter {hash}, common bytes {actual.AsSpan().CommonPrefixLength(expected)}/{expected.Length}.");
        Console.WriteLine($"FM converter and decoder reset: {expected.Length} trace bytes, {hash}");
        var converter = new OplRateConverter(48_000, 44_100, 2);
        try { converter.GetData(-1); throw new InvalidOperationException(); } catch (ArgumentOutOfRangeException) { }
        try { converter.PutData(2, 1); throw new InvalidOperationException(); } catch (ArgumentOutOfRangeException) { }
    }

    // Both implementations receive exactly the same commands. A response is
    // a 32-bit sample pair or previous mask, followed by register and status.
    private readonly record struct Op(char Code, int A = 0, int B = 0, int C = 0)
    {
        internal int Records => Code is 'A' or 'B' ? A : 1;
    }

    private static void Check(OplModel model, string baseline, string? exe)
    {
        var commands = Script(model);
        byte[] actual = Replay(commands);
        byte[] expected = exe is null ? actual : Native(exe, commands);
        string hash = Convert.ToHexString(SHA256.HashData(expected));
        if (hash != baseline)
            throw new InvalidOperationException($"{model} {(exe is null ? "managed" : "native")} trace {hash}, expected {baseline}.");
        if (expected.Length != actual.Length)
            throw new InvalidOperationException($"{model} returned {actual.Length} trace bytes, expected {expected.Length}.");
        int mismatch = actual.AsSpan().CommonPrefixLength(expected);
        if (mismatch == actual.Length) return;
        int record = mismatch / 6;
        for (int i = 0; i < commands.Count; i++)
        {
            Op op = commands[i];
            if (record < op.Records)
                throw new InvalidOperationException(
                    $"{model} command {i} {op}, record {record}, byte {mismatch % 6}: " +
                    $"got {actual[mismatch]:X2}, expected {expected[mismatch]:X2}.");
            record -= op.Records;
        }
    }

    private static List<Op> Script(OplModel model)
    {
        var script = new List<Op>();
        void Write(int reg, int value) => script.Add(new('W', reg, value & 255));
        void Io(int reg, int value)
        {
            script.Add(new('I', 0, reg));
            script.Add(new('I', 1, value & 255));
        }
        void Mono(int samples) => script.Add(new('A', samples));
        void Stereo(int samples) => script.Add(new('B', samples));
        void Mask(int mask) => script.Add(new('M', mask));

        script.Add(new('N', (int)model, 49716));
        for (int reg = 0; reg < 256; reg++)
            script.Add(new('I', 0, reg)); // Read all power-on values.
        Mono(17);
        Io(2, 0xff);
        Io(3, 0xfe);
        Io(4, 3);
        Mono(39);
        foreach (int control in new[] { 0x43, 0x23, 0x63, 0x80, 3, 0x80, 0 })
        {
            Io(4, control);
            Mono(13);
        }
        script.Add(new('R'));

        // Configure every slot independently. Exercise level scaling, feedback,
        // additive and FM algorithms, vibrato, tremolo and all four waveforms.
        Write(1, 0x20);
        for (int channel = 0; channel < 9; channel++)
        {
            for (int side = 0; side < 2; side++)
            {
                int slot = 8 * (channel / 3) + channel % 3 + side * 3;
                Write(0x20 + slot, 0xe0 | ((slot * 7) & 31));
                Write(0x40 + slot, (slot << 6) | (slot & 15));
                Write(0x60 + slot, 0xf0 - (slot % 4) * 16 + (slot & 15));
                Write(0x80 + slot, slot * 53 + 7);
                Write(0xe0 + slot, slot & 3);
            }
            Io(0xc0 + channel, 15 - channel);
            Io(0xa0 + channel, channel * 113 + 0x91);
            Io(0xb0 + channel, 0x20 | (channel * 13 & 31));
        }
        Mono(4093);
        Write(1, 0);
        Write(0xe3, 2); // Wave selection disabled.
        Mono(223);
        Write(1, 0x20);
        Write(0xe3, 2);
        Mono(223);

        // Both bass drum algorithms, individual percussion gates and masks.
        foreach (int algorithm in new[] { 14, 15 })
        {
            Write(0xc6, algorithm);
            foreach (int gate in new[] { 0x20, 0x31, 0x22, 0x24, 0x28, 0xff, 0xe0, 0xff })
            {
                Write(0xbd, gate);
                Mono(193);
            }
        }
        for (int i = 0; i < 15; i++)
        {
            Mask(1 << i);
            script.Add(new('P', i, i & 3));
            script.Add(new('F', i, 8191 - 293 * i, 367 * i));
            Stereo(91);
        }
        Mask(0x7fff);
        Stereo(23);
        Mask(0);
        Write(0xbd, 0xc0);
        Write(8, 0xc0); // CSM key pulses on timer 1 overflow, note select.
        Write(2, 0xfa);
        Write(4, 1);
        Mono(1417);
        Io(4, 0x80);
        Write(4, 0);
        Write(8, 0);
        for (int i = 0; i < 9; i++) Write(0xb0 + i, 31 - i);
        Mono(1031);

        // Reprogram the converter on a running chip. Include both bypass
        // rates and the first fractional rate above them.
        Write(0xb0, 0x3f);
        Write(0xb3, 0x3b);
        foreach (int rate in new[] { 8000, 22050, 44100, 49715, 49716, 49717, 96000, 192000, 48000 })
        {
            script.Add(new('S', rate));
            Stereo(677);
            Mono(349);
        }
        script.Add(new('X'));
        Stereo(113);
        script.Add(new('R'));
        script.Add(new('L'));
        Stereo(499);
        script.Add(new('N', (int)model, 48000));
        script.Add(new('L')); // A second instance retains its own converter buffers.
        Stereo(499);

        // Exercise every register including gaps in the operator map.
        script.Add(new('R'));
        for (int reg = 0; reg < 256; reg++)
        {
            Io(reg, reg * 101 + 71);
            Mono(7);
        }
        script.Add(new('C', (int)OplModel.Ym3812));
        Write(1, 0x20);
        Write(0xe0, 3);
        Mono(227);
        script.Add(new('C', (int)model));
        if (model == OplModel.Y8950)
            Adpcm(script);
        return script;
    }

    private static void Adpcm(List<Op> script)
    {
        void Write(int reg, int value) => script.Add(new('W', reg, value));
        script.Add(new('R'));
        script.Add(new('D', 0, 0, 137));
        script.Add(new('D', 1, 0, 239));
        foreach (int mode in new[] { 0, 1, 2 }) // 256 KiB RAM, ROM, 64 KiB RAM
        {
            Write(4, 0); // Expose buffer-ready, busy and end-of-sample status.
            Write(8, mode);
            Write(9, 1);
            Write(10, 0);
            Write(11, 5);
            Write(12, 0);
            Write(16, 0x31);
            Write(17, 0xd7);
            Write(18, 0xff);
            Write(7, 0x80);
            script.Add(new('A', 521)); // Finish without repeat.
            Write(4, 0x80);
            Write(7, 0x90);
            script.Add(new('B', 163));
            script.Add(new('X'));
            Write(7, 0x81);
            script.Add(new('A', 23));
            script.Add(new('D', mode & 1, 0, 61 + mode));
            script.Add(new('L')); // Restoring engine state must preserve newly loaded data.
            script.Add(new('B', 419));
            Write(7, 0x88);
            script.Add(new('A', 31));
            Write(7, 1);
        }
        script.Add(new('R'));
        Write(7, 0x60); // Feed RAM through the data register.
        for (int i = 0; i < 64; i++) Write(15, i * 19 & 255);
        Write(11, 9);
        Write(17, 0x7f);
        Write(18, 0xac);
        Write(7, 0x90);
        script.Add(new('A', 1037));
    }

    private static byte[] Replay(List<Op> commands)
    {
        using var buffer = new MemoryStream(6 * commands.Sum(op => op.Records));
        using var writer = new BinaryWriter(buffer);
        OplChip chip = null!;
        OplRateConverter converter = null!;
        OplState state = default!;
        foreach (var (code, a, b, c) in commands)
        {
            uint value = 0;
            switch (code)
            {
                case 'N': chip = new OplChip((OplModel)a, b); break;
                case 'Q': chip.SetQuality((byte)a); break;
                case 'V': converter = new OplRateConverter(a / 72.0, b, c); break;
                case 'Z': converter.Reset(); break;
                case 'J': converter.PutData(a, (short)b); break;
                case 'G': value = unchecked((ushort)converter.GetData(a)); break;
                case 'C': chip.SetChipType((OplModel)a); break;
                case 'W': chip.WriteRegister(a, (byte)b); break;
                case 'I': chip.WriteIO(a, (byte)b); break;
                case 'R': chip.Reset(); break;
                case 'S': chip.SetRate(a); break;
                case 'M': value = chip.SetMask((uint)a); break;
                case 'P': chip.SetPan(a, (byte)b); break;
                case 'F': chip.SetPanFine(a, b / 8192f, c / 8192f); break;
                case 'D':
                    var data = new byte[2048];
                    for (int i = 0; i < data.Length; i++)
                        data[i] = unchecked((byte)((i * 197 + c) ^ (i >> 2) ^ (i * i >> 4)));
                    chip.WriteAdpcmData(a != 0, b, data);
                    break;
                case 'X': state = chip.SaveState(); break;
                case 'L': chip.RestoreState(state); break;
                case 'A':
                    for (int i = 0; i < a; i++) Emit(unchecked((ushort)chip.Calculate()));
                    continue;
                case 'B':
                    for (int i = 0; i < a; i++)
                    {
                        var (left, right) = chip.CalculateStereo();
                        Emit(unchecked((ushort)left | ((uint)(ushort)right << 16)));
                    }
                    continue;
                default: throw new InvalidOperationException($"Unknown OPL probe command {code}.");
            }
            Emit(value);
        }
        return buffer.ToArray();

        void Emit(uint payload)
        {
            writer.Write(payload);
            writer.Write(chip.ReadIO());
            writer.Write(chip.ReadStatus());
        }
    }

    private static byte[] Native(string exe, List<Op> commands)
    {
        using var child = Process.Start(new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        }) ?? throw new InvalidOperationException("Failed to start OPL reference.");
        using var buffer = new MemoryStream();
        Task copy = child.StandardOutput.BaseStream.CopyToAsync(buffer);
        foreach (var (code, a, b, c) in commands)
            child.StandardInput.WriteLine(FormattableString.Invariant($"{code} {a} {b} {c}"));
        child.StandardInput.Close();
        copy.GetAwaiter().GetResult();
        child.WaitForExit();
        if (child.ExitCode != 0)
            throw new InvalidOperationException($"OPL reference exited with {child.ExitCode}.");
        return buffer.ToArray();
    }
}
