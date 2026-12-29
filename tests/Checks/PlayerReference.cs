// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ReSidFp;
using SidPlayFp;
using SidPlayFp.C64;
using SidPlayFp.Opl;

namespace Checks;

internal static class PlayerReference
{
    private const string Baseline = "CB0127C0786594C3F9CC889296DB03F4549209F66E15D8C6E879C3E52C3E80AE";
    private const string ExpansionBaseline = "CD6824F8F9AF5540CF167703F8D082F1ACCBA2A948D8F9B2BFFB9AC8981B972F";
    private const string MusBaseline = "58E289027C223A7B7263F5EA13AD284BBE24A085E067D4CFEAC92010E6AC6E12";
    private readonly record struct Case(string Name, byte[] File, int Song, PlaybackOptions Options, string? FileName = null);

    private static IEnumerable<Case> Cases()
    {
        PlaybackOptions standard = new();
        yield return new("PSID1", PlayerFiles.Make(1), 0, standard);
        yield return new("PAL VBI", PlayerFiles.Make(2), 1, standard);
        yield return new("NTSC CIA", PlayerFiles.Make(2, flags: 0x28), 2,
            standard with { PowerOnDelay = 8191, CiaModel = CiaModel.Mos6526, SampleRate = 44100 });
        yield return new("2SID", PlayerFiles.Make(3, chips: 2, flags: 0x94), 3,
            standard with { Stereo = true, ZeroXY = true, Sampling = SamplingMethod.Decimate });
        yield return new("3SID", PlayerFiles.Make(4, chips: 3, flags: 0x194, page: 0x34), 2,
            standard with { Stereo = true, DigiBoost = true, CiaModel = CiaModel.Mos6526W4485 });
        yield return new("4SID", PlayerFiles.Make(5, chips: 4, flags: 0x168), 2,
            standard with { Stereo = true, SampleRate = 96000 });
        yield return new("4SID mono", PlayerFiles.Make(5, chips: 4), 1, standard);
        yield return new("2SID mono", PlayerFiles.Make(3, chips: 2), 1, standard);
        yield return new("3SID mono", PlayerFiles.Make(4, chips: 3), 1, standard);
        yield return new("BASIC bank", PlayerFiles.Make(2, load: 0xa000), 1, standard);
        yield return new("KERNAL bank", PlayerFiles.Make(2, load: 0xe000), 1, standard);
        foreach (C64Model model in Enum.GetValues<C64Model>())
        {
            yield return new($"RSID {model}", PlayerFiles.Make(2 + (int)model % 4, true, nmi: true), 1,
                standard with { DefaultC64Model = model, ForceC64Model = true, PowerOnDelay = 97,
                    ForceSidModel = true, CiaModel = (CiaModel)((int)model % 3), Stereo = true });
        }
    }

    internal static void Run(string? oracle)
    {
        int[] budgets = [0, 1, 3, 80, 128, 303, 977, 3333, 13457, 20000, 24680,
            500, 14031, 19189, 11, 19997, 20000, 20000, 20000, 20000, 20000];
        Compare(oracle, Cases(), budgets, Baseline);
        Expansions(oracle);
        if (FormatChecks.Images != null) Mus(oracle);
        else Console.WriteLine("MUS guest playback skipped. Set SIDPLAYFPNET_MUS to the local images directory.");
    }

    internal static void Mus(string? oracle)
    {
        var probes = new List<Case>();
        foreach (var engine in new[] { SidEngine.ReSidFp, SidEngine.SidLite })
        {
            var cfg = new PlaybackOptions { Engine = engine };
            byte[] mono = FormatChecks.Mus(0x11);
            probes.Add(new($"{engine} MUS", mono, 1, cfg));
            probes.Add(new($"{engine} MUS/STR", [.. mono, .. FormatChecks.Mus(0x15)], 1,
                cfg with { Stereo = true, ForceC64Model = true, DefaultC64Model = C64Model.Ntsc, SampleRate = 44100 }));
        }
        Compare(oracle, probes, Enumerable.Repeat(8000, 100).ToArray(), MusBaseline);
    }

    internal static void Programs(string oracle, string[] roms)
    {
        var probes = new List<Case>();
        var options = new PlaybackOptions { KernalRom = File.ReadAllBytes(roms[0]), BasicRom = File.ReadAllBytes(roms[1]),
            CharacterRom = File.ReadAllBytes(roms[2]) };
        foreach (var engine in new[] { SidEngine.ReSidFp, SidEngine.SidLite })
        {
            var cfg = options with { Engine = engine };
            probes.Add(new($"{engine} PRG", FormatChecks.Prg(), 1, cfg, "test.prg"));
            probes.Add(new($"{engine} P00", FormatChecks.P00(), 1,
                cfg with { Stereo = true, SampleRate = 44100 }, "test.p00"));
        }
        Compare(oracle, probes, Enumerable.Repeat(8000, 100).ToArray(), null, roms);
    }

    private static IEnumerable<Case> ExpansionCases()
    {
        var lite = new PlaybackOptions { Engine = SidEngine.SidLite };
        yield return new("Lite PAL", PlayerFiles.Make(2), 1, lite);
        yield return new("Lite NTSC", PlayerFiles.Make(2, flags: 0x28), 2,
            lite with { SampleRate = 44100, DigiBoost = true, Sampling = SamplingMethod.Decimate });
        yield return new("Lite RSID", PlayerFiles.Make(3, true, nmi: true), 1,
            lite with { SampleRate = 8000, DefaultC64Model = C64Model.Drean, ForceC64Model = true });
        yield return new("Lite 3SID", PlayerFiles.Make(4, chips: 3, flags: 0x194), 2,
            lite with { Stereo = true, SampleRate = 32000 });
        foreach (var engine in new[] { SidEngine.ReSidFp, SidEngine.SidLite })
        foreach (var model in new[] { OplModel.Ym3526, OplModel.Ym3812 })
        {
            var cfg = new PlaybackOptions { Engine = engine, OplModel = model };
            yield return new($"{engine} {model} mono", PlayerFiles.Make(5, flags: 0x814, fm: true), 1, cfg);
            yield return new($"{engine} {model} 2SID", PlayerFiles.Make(5, flags: 0x824, chips: 2, fm: true), 2,
                cfg with { Stereo = true, SampleRate = 44100, PowerOnDelay = 127 });
            yield return new($"{engine} {model} forced", PlayerFiles.Make(2, flags: 0x28, fm: true), 2,
                cfg with { ForceOpl = true, Stereo = true, SampleRate = engine == SidEngine.SidLite ? 32000 : 96000 });
        }
    }

    internal static void Expansions(string? oracle)
    {
        // The native expansion has a fixed 20 ms buffer. Leave headroom for
        // extra samples produced by rounding at each I/O access.
        int[] budgets = [0, 1, 125, 390, 40, 1000, 3401, 5603, 7777, 8979, 4000, 5294, 7023,
            12000, 11500, 11920, 183, 9999, 10010, 11223, 5888, 12000, 9191, 9575, 12000, 12000];
        Compare(oracle, ExpansionCases(), budgets, ExpansionBaseline);
    }

    internal static void Local(string oracle, int blocks, string[] paths, string[]? roms = null,
        SidEngine engine = SidEngine.ReSidFp)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blocks);
        PlaybackOptions options = new() { Stereo = true, Engine = engine };
        if (roms != null)
            options = options with { KernalRom = File.ReadAllBytes(roms[0]), BasicRom = File.ReadAllBytes(roms[1]),
                CharacterRom = File.ReadAllBytes(roms[2]) };
        var cases = paths.Select(path => new Case(Path.GetFileName(path), File.ReadAllBytes(path), 0,
            options));
        Compare(oracle, cases, Enumerable.Repeat(8000, blocks).ToArray(), null, roms);
    }

    private static void Compare(string? oracle, IEnumerable<Case> cases, int[] budgets, string? baseline,
        string[]? roms = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int files = 0, mismatches = 0;
        long samples = 0, frames = 0;
        foreach (var test in cases)
        {
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
            var locations = new List<(int Start, string Name)>();
            var options = test.Options;
            var tune = test.FileName == null ? SidTune.Parse(test.File) : SidTune.Parse(test.File, test.FileName);
            if (tune.FileType is SidFileType.Mus or SidFileType.MusStr)
                tune = tune.WithMusPlayers(FormatChecks.Images ?? throw new InvalidOperationException("Set SIDPLAYFPNET_MUS."));
            var player = new SidPlayer(tune, test.Song, options);
            bool hasFm = player.Tune.FmOpl || options.ForceOpl;
            if (player.Engine != options.Engine || player.OplModel != (hasFm ? options.OplModel : null))
                throw new InvalidOperationException($"Engine selection failed for {test.Name}.");
            int peak = 0;
            int active = 0;
            void Mark(string name) => locations.Add(((int)data.Position, name));
            Mark("chip count");
            writer.Write((ushort)player.ChipCount);
            void Audio(ReadOnlySpan<short> pcm)
            {
                foreach (short sample in pcm) writer.Write(sample);
                samples += pcm.Length;
            }
            for (int i = 0; i < budgets.Length; i++)
            {
                int count = player.Play(budgets[i]);
                frames += count;
                Mark($"block {i} frames");
                writer.Write((ushort)count);
                Mark($"block {i} timer");
                writer.Write(player.Cia1TimerA);
                for (int index = 0; index < player.ChipCount; index++)
                {
                    Mark($"block {i} SID {index} registers");
                    writer.Write(player.GetSidStatus(index));
                    if (player.GetSidStatus(index)[4] != 0) active |= 1 << index;
                    Mark($"block {i} SID {index} PCM");
                    Audio(player.GetChipSamples(index));
                }
                if (hasFm)
                {
                    if (player.OplSamples.Length != count) throw new InvalidOperationException("FM frame count.");
                    Mark($"block {i} FM");
                    Audio(player.OplSamples);
                    foreach (short value in player.OplSamples) peak = Math.Max(peak, Math.Abs((int)value));
                }
                Mark($"block {i} mix");
                Audio(player.MixedSamples);
            }
            if (baseline == ExpansionBaseline && hasFm && (peak < 64 || player.GetSidStatus(0)[2] != 0x71))
                throw new InvalidOperationException($"FM synthesis or readback failed for {test.Name}.");
            if ((baseline == MusBaseline || test.FileName != null) && active != (1 << player.ChipCount) - 1)
                throw new InvalidOperationException($"No SID voice activity for {test.Name}, mask {active}.");
            if (test.FileName != null && player.GetSidStatus(0)[1] != 0x53)
                throw new InvalidOperationException($"BASIC probe did not start for {test.Name}.");
            byte[] managed = data.ToArray();
            byte[] native = oracle == null ? managed : Native(oracle, test, budgets, roms);
            hash.AppendData(native);
            if (!managed.AsSpan().SequenceEqual(native))
            {
                int p = 0;
                while (p < Math.Min(managed.Length, native.Length) && managed[p] == native[p]) ++p;
                var part = locations.Last(x => x.Start <= p);
                string Around(byte[] src) => Convert.ToHexString(src.AsSpan(p, Math.Min(8, src.Length - p)));
                Console.Error.WriteLine($"{test.Name} {part.Name} byte {p - part.Start}, " +
                    $"C# {Around(managed)} ({managed.Length}), C++ {Around(native)} ({native.Length})");
                ++mismatches;
            }
            files++;
        }
        string digest = Convert.ToHexString(hash.GetHashAndReset());
        Console.WriteLine($"Player: {files} files, {frames} frames, {samples} PCM values, {digest}");
        if (mismatches != 0) throw new InvalidOperationException($"{mismatches} mismatching streams.");
        if (baseline != null && digest != baseline) throw new InvalidOperationException("Player baseline changed.");
    }

    private static byte[] Native(string path, Case test, int[] budgets, string[]? roms)
    {
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("--player");
        if (roms != null) foreach (string rom in roms) start.ArgumentList.Add(rom);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start C++ player.");
        using var result = new MemoryStream();
        var output = process.StandardOutput.BaseStream.CopyToAsync(result);
        var errors = process.StandardError.ReadToEndAsync();
        var o = test.Options;
        static int Flag(bool flag) => flag ? 1 : 0;
        string prefix = test.FileName == null ? "" : test.FileName + ":";
        process.StandardInput.WriteLine($"{prefix}{Convert.ToHexString(test.File)} {test.Song} {o.SampleRate} " +
            $"{o.PowerOnDelay} {(int)o.DefaultC64Model} {Flag(o.ForceC64Model)} {(int)o.CiaModel} " +
            $"{(int)o.DefaultSidModel - 1} {Flag(o.ForceSidModel)} {Flag(o.DigiBoost)} {(int)o.Sampling} " +
            $"{Flag(o.Stereo)} {Flag(o.ZeroXY)} {(int)o.Engine} {(int)o.OplModel} {Flag(o.ForceOpl)} " +
            $"{budgets.Length} {string.Join(' ', budgets)}");
        process.StandardInput.Close();
        if (!process.WaitForExit(90000))
        {
            process.Kill();
            throw new TimeoutException(test.Name);
        }
        output.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{test.Name} C++ player {process.ExitCode}: {errors.Result}");
        return result.ToArray();
    }
}
