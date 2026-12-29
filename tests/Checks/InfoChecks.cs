// SPDX-License-Identifier: GPL-2.0-or-later
// Public SidInfo checks against the native 3.3.0 results from tools/info-reference.cpp.
using System.Diagnostics;
using System.Text;
using SidPlayFp;

namespace Checks;

internal static class InfoChecks
{
    private const string Empty = "0|0|0|||||0|0";

    internal static void Run(string? exe = null, string? romDirectory = null)
    {
        var commands = new List<string> { "I" };
        var results = new List<string>();
        void Check(string actual, string? expected)
        {
            if (expected != null && actual != expected)
                throw new InvalidOperationException($"SidInfo {results.Count}: [{actual}] vs [{expected}].");
            results.Add(actual);
        }

        using var player = new SidPlayer();
        SidInfo info = player.Info;
        if (info.Name != "libsidplayfp" || info.Version != "3.3.0" || info.NumberOfCredits != 4 ||
            info.GetCredits(-1) != "" || info.GetCredits(4) != "" || info.GetSidModel(-1) != SidModel.Unknown)
            throw new InvalidOperationException("Unexpected engine metadata or index fallback.");
        var credits = new StringBuilder($"{info.Name}|{info.Version}|{info.NumberOfCredits}");
        for (int i = 0; i <= info.NumberOfCredits; i++)
            credits.Append('|').Append(info.GetCredits(i).Replace("\n", "\\n"));
        Check(credits.ToString(), null);
        Check(Dump(info), Empty);

        void Roms(byte[] kernal, byte[] basic, byte[] chargen, string? expected)
        {
            static string Input(byte[] data) => data.Length == 0 ? "-" : Convert.ToHexString(data);
            commands.Add($"R {Input(kernal)} {Input(basic)} {Input(chargen)}");
            player.SetRoms(kernal, basic, chargen);
            Check(Dump(player.Info), expected);
            player.SetRoms([]);
            Check(Dump(player.Info), Empty);
        }
        Roms(new byte[8192], new byte[8192], new byte[4096],
            "0|0|0||Unknown Rom|Unknown Rom|Unknown Rom|0|0");
        Roms([], [], new byte[4096], "0|0|0||||Unknown Rom|0|0");
        int roms = 0;
        if (romDirectory != null)
        {
            if (exe == null) throw new ArgumentException("Local ROM checks need the native reference.");
            foreach (string path in Directory.EnumerateFiles(romDirectory, "*.bin"))
            {
                string name = Path.GetFileName(path);
                if (name.StartsWith("kernal-", StringComparison.OrdinalIgnoreCase))
                    Roms(File.ReadAllBytes(path), [], [], null);
                else if (name.StartsWith("basic-", StringComparison.OrdinalIgnoreCase))
                    Roms([], File.ReadAllBytes(path), [], null);
                else if (name.StartsWith("chargen-", StringComparison.OrdinalIgnoreCase))
                    Roms([], [], File.ReadAllBytes(path), null);
                else continue;
                roms++;
            }
            if (roms == 0) throw new InvalidDataException("No C64 ROM images found.");
        }

        // PSID v4, three SIDs (6581, 8580, inherit), VBI and CIA subtunes, two RTS bytes.
        byte[] file = new byte[128];
        "PSID"u8.CopyTo(file);
        file[5] = 4;
        file[7] = 124;
        file[15] = 2;
        file[17] = 1;
        file[21] = 2;
        file[122] = 0x42;
        file[123] = 0x44;
        file[125] = 0x10;
        file[126] = file[127] = 0x60;
        void Tune(SidClock clock, int song, C64Model model, bool force, int delay, string speed,
            bool forceSid = false, bool silent = false)
        {
            file[119] = (byte)(0x90 | ((int)clock << 2));
            var options = new PlaybackOptions
            {
                DefaultC64Model = model, ForceC64Model = force, ForceSidModel = forceSid,
                DefaultSidModel = SidModel.Mos8580, Engine = silent ? SidEngine.None : SidEngine.SidLite,
                PowerOnDelay = delay
            };
            commands.Add($"T {Convert.ToHexString(file)} {song} {delay} {(int)model} " +
                $"{(force ? 1 : 0)} {(forceSid ? 1 : 0)} {(silent ? 1 : 0)}");
            using var loaded = new SidPlayer(SidTune.Parse(file), song, options);
            string models = silent ? "0|0" : forceSid ? "3|2|2|2|0" : "3|1|2|1|0";
            Check(Dump(loaded.Info), $"1024|256|{8000 + delay}|{speed}||||{models}");
        }
        Tune(SidClock.Pal, 1, C64Model.Ntsc, false, 0, "50 Hz VBI (PAL)");
        Tune(SidClock.Ntsc, 1, C64Model.Pal, false, 1, "60 Hz VBI (NTSC)");
        Tune(SidClock.Pal, 1, C64Model.OldNtsc, true, 123, "50 Hz VBI (NTSC FIXED)");
        Tune(SidClock.Ntsc, 1, C64Model.Drean, true, 0, "60 Hz VBI (PAL FIXED)");
        Tune(SidClock.Any, 2, C64Model.Drean, false, 4000, "CIA (PAL)");
        Tune(SidClock.Pal, 2, C64Model.PalM, true, 8191, "CIA (NTSC)", forceSid: true);
        Tune(SidClock.Unknown, 1, C64Model.Pal, false, 0, "50 Hz VBI (PAL)", silent: true);

        if (exe != null) Compare(exe, commands, results);
        Console.WriteLine($"SidInfo: {results.Count} matching results, {roms} optional local ROMs.");
    }

    private static string Dump(SidInfo info)
    {
        var line = new StringBuilder($"{info.DriverAddress}|{info.DriverLength}|{info.PowerOnDelay}|");
        line.Append(info.SpeedString).Append('|').Append(info.KernalDescription).Append('|')
            .Append(info.BasicDescription).Append('|').Append(info.ChargenDescription).Append('|')
            .Append(info.NumberOfSids);
        for (int i = 0; i <= info.NumberOfSids; i++)
            line.Append('|').Append((int)info.GetSidModel(i));
        return line.ToString();
    }

    private static void Compare(string exe, List<string> commands, List<string> results)
    {
        var start = new ProcessStartInfo(Path.GetFullPath(exe))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        using var process = Process.Start(start) ?? throw new IOException("Cannot start SidInfo reference.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        foreach (string command in commands) process.StandardInput.WriteLine(command);
        process.StandardInput.Close();
        process.WaitForExit();
        string[] native = output.GetAwaiter().GetResult().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        if (process.ExitCode != 0 || native.Length != results.Count)
            throw new IOException($"SidInfo reference returned {native.Length} lines with code {process.ExitCode}.");
        for (int i = 0; i < native.Length; i++)
            if (native[i] != results[i])
                throw new InvalidOperationException($"SidInfo {i}: native [{native[i]}], managed [{results[i]}].");
    }
}
