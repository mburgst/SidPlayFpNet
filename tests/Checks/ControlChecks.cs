// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ReSidFp;
using SidPlayFp;
using SidPlayFp.Opl;

namespace Checks;

// One process and one machine per sequence, including all reloads, resets and model changes.
internal static class ControlChecks
{
    private const string Baseline = "6E6C9DA97B57DDC304D3F6FEBF6F6A8052F5AB876E332255BBDB84F8AB35D336";
    private readonly record struct Op(char Code, int A = 0, int B = 0, int C = 0);

    private static byte[] Probe()
    {
        byte[] file = PlayerFiles.Make(1, chips: 3);
        // Repeat control, routing and volume writes. The ordinary player probes
        // mostly write these at init, which would mask a late mute implementation.
        int p = 120 + 0x200;
        foreach (int chip in new[] { 0, 0x20, 0x40 })
        {
            foreach (var (reg, value) in new[] { (4, 0x71), (11, 0x21), (18, 0x81), (23, 0x97), (24, 0x1b) })
            {
                file[p++] = 0xa9; file[p++] = (byte)value;
                file[p++] = 0x8d; file[p++] = (byte)(reg + chip); file[p++] = 0xd4;
            }
        }
        file[p] = 0x60;
        return file;
    }

    private static IEnumerable<(string Name, byte[] File, Op[] Commands)> Scripts()
    {
        var play = Enumerable.Repeat(new Op('P', 9300), 6).ToArray();
        Op[] settings = [new('A', 0, 33), new('A', 1, 80), new('A', 2, 87), new('A', 3, 54),
            new('A', 4, 12), new('A', 5, 37), new('A', 6, 2), new('A', 7, 2), new('A', 8, 0), new('A', 9, 1)];
        foreach (int engine in new[] { 0, 1 })
        {
            yield return ($"mute-{engine}", Probe(), [
                new('C', engine, 48000, 3), new('L', 1), new('I', 1), .. play,
                new('M', 0, 0, 1), new('M', 1, 1, 1), new('M', 2, 2, 1), new('M', 0, 3, 1),
                new('F', 2, 0), new('M', 3, 0, 1), new('M', 0, 4, 1), new('F', 4, 0), .. play,
                new('X', 37), new('I', 0), new('X', 77), new('P', 0), new('P', 1), new('P', 25000),
                new('Z', 1), new('R'), .. play, new('F', 2, 1), new('M', 0, 3), new('M', 0, 0),
                new('M', 1, 1), new('M', 2, 2), .. play, new('L', 2), .. play, new('U'), new('P', 1)
            ]);
        }
        yield return ("builder", PlayerFiles.Make(4, chips: 3, flags: 0x194), [
            new('C', 0, 44100, 3), .. settings, new('L', 1), new('I', 1), .. play,
            new('A', 0, 85), new('A', 1, 23), new('A', 2, 55), .. play,
            new('A', 3, 94), new('A', 4, 84), new('A', 5, 11), .. play,
            new('A', 6, 1), new('A', 7, 0), new('A', 8, 7), new('A', 9, 0), .. play,
            new('R'), .. play, new('C', 0, 44100, 3), new('P', 4000), new('C', 0, 96000, 15), .. play,
            new('C', 1, 32000), .. play, new('C', 0, 48000), new('L', 3), .. play
        ]);
        yield return ("fallback", Probe(), [
            new('P', 1), new('C', 0, 48000, 2), new('L', 1), .. play, new('C', 0, 48000, 1), .. play,
            new('C', 0, 7999, 1), new('P', 1234), new('C', 1, 48000), .. play, new('U'), new('L', 3), .. play
        ]);
        yield return ("FM restart", PlayerFiles.Make(2, flags: 0x28, fm: true), [
            new('C', 1, 44100, 16), new('L', 1), .. play, new('R'), .. play,
            new('L', 2), .. play, new('C', 0, 48000, 48), .. play, new('C', 1, 44100), .. play
        ]);
        yield return ("silent", PlayerFiles.Make(2), [
            new('C', 2, 48000), new('L', 1), .. play, new('R'), .. play, new('C', 1, 44100), .. play
        ]);
        yield return ("FM-only output", PlayerFiles.Make(2, fm: true), [
            new('C', 2, 44100, 16), new('L', 1), new('I', 1), .. play,
            new('B', 0, 0, 127), new('X', 127), new('I', 0), new('X', 127)
        ]);
        yield return ("mutable buffers", PlayerFiles.Make(4, chips: 3, fm: true), [
            new('C', 1, 44100, 16), new('L', 1), new('I', 1), .. play,
            new('B', 0, 0, 127), new('X', 31), new('X', 127), new('I', 0), new('X', 63), new('P', 9300)
        ]);
        byte[] bad = PlayerFiles.Make(2);
        bad[126] = 2;
        yield return ("halt", bad, [new('C', 1, 48000), new('L', 1), new('P', 5000)]);
        yield return ("debug", PlayerFiles.Make(2), [
            new('C', 1, 32000), new('D', 1), new('L', 2), new('P', 1450), new('P', 18000), new('D', 0),
            .. Enumerable.Repeat(new Op('P', 16000), 85)
        ]);
    }

    internal static void Run(string? reference)
    {
        Validate();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int failures = 0, commands = 0, samples = 0, traces = 0;
        foreach (var (name, file, script) in Scripts())
        {
            var locations = new List<(int Offset, string What)>();
            var (data, trace) = Managed(file, script, locations, ref samples);
            var (expected, log) = reference == null ? (data, trace) : Native(reference, file, script);
            commands += script.Length;
            traces += log.Length;
            hash.AppendData(expected);
            hash.AppendData(log);
            if (!data.AsSpan().SequenceEqual(expected))
            {
                int pos = Difference(data, expected);
                var part = locations.Last(l => l.Offset <= pos);
                string Show(byte[] b) => Convert.ToHexString(b.AsSpan(pos, Math.Min(16, b.Length - pos)));
                Console.Error.WriteLine($"{name} {part.What} +{pos - part.Offset}: C# {Show(data)}, C++ {Show(expected)}");
                ++failures;
            }
            if (!trace.AsSpan().SequenceEqual(log))
            {
                int p = Math.Max(0, Difference(trace, log) - 70);
                string Show(byte[] b) => Encoding.Latin1.GetString(b, p, Math.Min(200, b.Length - p));
                Console.Error.WriteLine($"{name} trace at {p}: C# {Show(trace)} vs C++ {Show(log)}");
                ++failures;
            }
        }
        string digest = Convert.ToHexString(hash.GetHashAndReset());
        Console.WriteLine($"Controls: {commands} operations, {samples} PCM values, {traces} trace bytes, {digest}");
        if (failures != 0 || digest != Baseline) throw new InvalidOperationException($"Control reference mismatch ({failures}).");
    }

    private static int Difference(byte[] a, byte[] b)
    {
        int p = 0;
        while (p < Math.Min(a.Length, b.Length) && a[p] == b[p]) ++p;
        return p;
    }

    private static (byte[], byte[]) Managed(byte[] file, Op[] script,
        List<(int Offset, string What)> locations, ref int samples)
    {
        using var fp = new ReSidFpBuilder("fp");
        using var lite = new SidLiteBuilder("lite");
        using var player = new SidPlayer();
        using var trace = new StringWriter(System.Globalization.CultureInfo.InvariantCulture) { NewLine = "\n" };
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.Latin1, leaveOpen: true);
        var tune = SidTune.Parse(file);
        void Field(string text) { writer.Write(text.Length); writer.Write(Encoding.Latin1.GetBytes(text)); }
        void Mark(string part) => locations.Add(((int)data.Position, part));
        int Pcm(ReadOnlySpan<short> pcm)
        {
            foreach (short value in pcm) writer.Write(value);
            return pcm.Length;
        }
        Mark("builder metadata");
        Field(fp.Credits); Field(lite.Credits); Field(fp.Name); Field(lite.Name); Field(fp.Error); Field(lite.Error);
        int i = 0;
        foreach (var op in script)
        {
            var (code, a, b, c) = op;
            int result = 1;
            string label = $"{i++} {code} {a}";
            Mark(label);
            switch (code)
            {
                case 'C':
                    var cfg = player.Options with
                    {
                        Builder = a switch { 0 => fp, 1 => lite, _ => null },
                        Engine = a == 2 ? SidEngine.None : SidEngine.ReSidFp, SampleRate = b, PowerOnDelay = 73,
                        SecondSidAddress = (ushort)((c & 64) != 0 ? 0xd800 : (c & 1) != 0 ? 0xd420 : 0),
                        ThirdSidAddress = (ushort)((c & 2) != 0 ? 0xd440 : 0),
                        DefaultC64Model = (c & 4) != 0 ? C64Model.Ntsc : C64Model.Pal,
                        ForceC64Model = (c & 4) != 0, ForceSidModel = (c & 8) != 0, DigiBoost = (c & 8) != 0,
                        ForceOpl = (c & 16) != 0, OplModel = (c & 32) != 0 ? OplModel.Ym3526 : OplModel.Ym3812
                    };
                    writer.Write(player.Options.Compare(cfg) ? 1 : 0);
                    result = player.Configure(cfg) ? 1 : 0;
                    break;
                case 'L': result = player.Load(tune, a) ? 1 : 0; break;
                case 'U': result = player.Load(null) ? 1 : 0; break;
                case 'D': player.Debug(a != 0, trace); break;
                case 'R': result = player.Reset() ? 1 : 0; break;
                case 'Z': player.ZeroXyHack(a != 0); break;
                case 'I': player.InitMixer(a != 0); break;
                case 'M': player.Mute(a, b, c != 0); break;
                case 'F': player.Filter(a, b != 0); break;
                case 'A':
                    switch (a)
                    {
                        case 0: fp.FilterCurve6581 = b / 100.0; break;
                        case 1: fp.FilterCurve8580 = b / 100.0; break;
                        case 2: fp.FilterRange6581 = b / 100.0; break;
                        case 3: fp.DacLeakage = b / 100.0; break;
                        case 4: fp.Offset6581 = b / 100.0; break;
                        case 5: fp.DcBlockerResistance = b / 100.0; break;
                        case 6: fp.WaveformStrength = (CombinedWaveforms)b; break;
                        case 7: fp.Capacitors6581 = (CapsType)b; break;
                        case 8: fp.NoiseLevel = b; break;
                        case 9: fp.StrongPulseSaw = b != 0; break;
                    }
                    break;
                case 'P':
                    if (!player.TryPlay(a, out result) || player.ChipCount == 0) break;
                    writer.Write(player.GetBufferSize(a)); writer.Write(player.GetBufferSize(65535));
                    writer.Write((int)player.Cia1TimerA);
                    for (int chip = 0; chip < player.ChipCount; ++chip)
                    {
                        Mark($"{label} registers {chip}"); writer.Write(player.GetSidStatus(chip));
                        Mark($"{label} SID {chip}"); samples += Pcm(player.GetChipSamples(chip));
                    }
                    Mark($"{label} OPL"); samples += Pcm(player.OplSamples);
                    Mark($"{label} mix"); writer.Write(player.MixedSamples.Length); samples += Pcm(player.MixedSamples);
                    break;
                case 'B':
                    if (!player.InstalledOpl || player.OplBuffer.Length < c) throw new InvalidOperationException();
                    samples += Pcm(player.OplBuffer[..c]);
                    for (int k = 0; k < c; k++)
                    {
                        for (int chip = 0; chip < player.ChipCount; chip++)
                            player.GetChipBuffer(chip)[k] = unchecked((short)(chip * 17 + k * 1222));
                        player.OplBuffer[k] = unchecked((short)(k * 765 - 32100));
                    }
                    break;
                case 'X':
                    var block = new short[a * player.Channels];
                    writer.Write(player.Mix(block, a)); samples += Pcm(block);
                    break;
            }
            Mark($"{label} state");
            writer.Write(result); writer.Write(fp.UsedDevices); writer.Write(lite.UsedDevices);
            writer.Write(player.ChipCount); writer.Write(player.OplModel.HasValue ? 1 : 0);
            writer.Write(player.TimeMs); writer.Write(player.Time); Field(player.Error);
            if (player.IsLoaded)
            {
                Mark($"{label} info");
                writer.Write((int)player.Info.DriverAddress); writer.Write((int)player.Info.DriverLength);
                writer.Write((int)player.Info.PowerOnDelay); Field(player.Info.SpeedString);
                for (int j = 0; j < player.ChipCount; j++) writer.Write((int)player.Info.GetSidModel(j));
            }
        }
        return (data.ToArray(), Encoding.Latin1.GetBytes(trace.ToString()));
    }

    private static (byte[], byte[]) Native(string exe, byte[] file, Op[] script)
    {
        using var p = Process.Start(new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        }) ?? throw new InvalidOperationException("Failed to start control reference.");
        using var output = new MemoryStream();
        using var trace = new MemoryStream();
        var copy = p.StandardOutput.BaseStream.CopyToAsync(output);
        var debug = p.StandardError.BaseStream.CopyToAsync(trace);
        p.StandardInput.WriteLine(Convert.ToHexString(file));
        foreach (var (code, a, b, c) in script) p.StandardInput.WriteLine($"{code} {a} {b} {c}");
        p.StandardInput.Close();
        if (!p.WaitForExit(90000)) { p.Kill(); throw new TimeoutException(exe); }
        Task.WhenAll(copy, debug).GetAwaiter().GetResult();
        if (p.ExitCode != 0) throw new InvalidOperationException($"Control reference failed with {p.ExitCode}.");
        return (output.ToArray(), trace.ToArray());
    }

    private static void Validate()
    {
        using var builder = new SidLiteBuilder();
        using var player = new SidPlayer();
        var tune = SidTune.Parse(Probe());
        var defaults = PlaybackOptions.NativeDefaults;
        if (defaults.Builder != null || defaults.Engine != SidEngine.None ||
            defaults.PowerOnDelay != 8192 || defaults.SampleRate != 48000)
            throw new InvalidOperationException("Native SidConfig defaults.");
        if (player.Reset() || player.GetBufferSize() != 0) throw new InvalidOperationException("Expected empty player.");
        player.SetPowerOnSeed(123);
        uint seed = unchecked(123u * 1103515245 + 12345);
        var opts = new PlaybackOptions { Builder = builder, PowerOnDelay = PlaybackOptions.RandomPowerOnDelay };
        if (!player.Configure(opts) || !player.Load(tune)) throw new InvalidOperationException(player.Error);
        for (int i = 0; i < 8; ++i)
        {
            seed = unchecked(seed * 13 + 1);
            if (player.Info.PowerOnDelay != 8000 + ((seed >> 3) & 8191) || player.TimeMs != 0)
                throw new InvalidOperationException("Startup delay or time origin.");
            player.Read(new short[1]);
            if (!player.Reset()) throw new InvalidOperationException(player.Error);
        }
        Span<byte> registers = stackalloc byte[32];
        if (!player.TryGetSidStatus(0, registers) || player.TryGetSidStatus(1, registers) ||
            player.TryGetSidStatus(0, registers[..31])) throw new InvalidOperationException("SID status bounds.");
        if (player.Configure(opts with { ThirdSidAddress = 0xd800 }) || player.IsLoaded ||
            player.Error != "SIDPLAYER ERROR: Unsupported SID address." || builder.UsedDevices != 0)
            throw new InvalidOperationException("Partial device allocation was not rolled back.");
        if (!player.Configure(opts) || !player.Load(tune)) throw new InvalidOperationException(player.Error);
        player.Unload();
        if (builder.UsedDevices != 0 || player.ChipCount != 0) throw new InvalidOperationException("Leaked device.");
    }
}
