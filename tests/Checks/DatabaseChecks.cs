// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Text;
using SidPlayFp;

namespace Checks;

/// <summary>Native v3.3.0 results from tools/database-reference.cpp, using synthetic data only.</summary>
internal static class DatabaseChecks
{
    private const string OldKey = "47ef77b7c7fa09b1dbe63bba58759691";
    private const string NewKey = "d4a619b6e41f4dda98efb616c5deba05";
    private const string Corrupt = "SID DATABASE ERROR: Database seems to be corrupt.";
    private const string Unloaded = "SID DATABASE ERROR: Songlength database not loaded.";
    private const string OpenFailed = "SID DATABASE ERROR: Unable to load the songlength database.";

    internal static void Run() => Run(null);

    internal static void Run(string? exe)
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("SidPlayFpNet-Database-");
        string path = Path.Combine(temp.FullName, "Songlengths Ä.md5");
        string bad = Path.Combine(temp.FullName, "missing-section.ini");
        try
        {
            File.WriteAllText(path, $"""
                outside=4:44
                [Other]
                {NewKey}=1:00
                [Database]ignored
                ; comment
                # comment
                {NewKey}    = 1:02.5 0:02.03 2:03.004(+)
                {OldKey}=2:03.999 0:30 1:04
                {NewKey}=0:01
                no equals here
                durations=0:00 0:03.4 1:02.05 2:03.006 1:70 11:15(-) 0:30
                [Broken
                kept=7:01
                [Other]
                other=3:30
                [Database]
                spaced   =    0:01.123	2:34
                 leading=3:00
                suffix=1:23(+) 0:45.7(-)
                malformed=1:02 xyz 0:00
                fraction=1:02.1234
                blank=1:02.
                negative=0:01.-1
                empty=
                unusual=:5 0:70 +2:01.3
                noSeconds=1:
                """.ReplaceLineEndings("\r\n"), new UTF8Encoding(false));
            File.WriteAllText(bad, "[database]\nkey=1:00\n");
            Compare(path, bad, exe);
        }
        finally
        {
            File.Delete(path);
            File.Delete(bad);
            temp.Delete();
        }
    }

    private static void Compare(string path, string bad, string? exe)
    {
        var db = new SidDatabase();
        var checks = new List<(string Command, string Expected, string Actual)>();
        void Open(string file, bool success)
        {
            bool opened = db.Open(file);
            if (opened != db.IsOpen)
                throw new InvalidOperationException("SidDatabase.IsOpen is inconsistent.");
            checks.Add(($"O {file}", success ? "1" : "0", opened ? "1" : "0"));
        }
        void Ms(string key, int song, int expected) =>
            checks.Add(($"M {song} {key}", $"{expected}", $"{db.LengthMs(key, song)}"));
        void Seconds(string key, int song, int expected) =>
            checks.Add(($"L {song} {key}", $"{expected}", $"{db.Length(key, song)}"));
        void Error(string expected) => checks.Add(("E", expected, db.Error));

        Error(Unloaded);
        Ms(NewKey, 1, -1);
        Seconds(OldKey, 1, 0);
        Open(path, true);
        Error(Unloaded);
        Ms(NewKey, 0, 0);
        Ms(NewKey, 1, 62500);
        Ms(NewKey, 2, 2030);
        Ms(NewKey, 3, 123004);
        Ms(NewKey, 4, -1);
        Error(Corrupt);
        Ms(NewKey.ToUpperInvariant(), 1, -1);
        Seconds(OldKey, 1, 123);
        Seconds("missing", 1, 0);
        foreach (string key in new[] { "other", "outside", "leading", "empty", "fraction", "blank", "negative" })
            Ms(key, 1, -1);
        Ms("kept", 1, 421000);
        Ms("spaced", 2, 154000);
        Ms("suffix", 2, 45700);
        Ms("malformed", 1, 62000);
        Ms("malformed", 3, -1);
        Ms("unusual", 1, 5000);
        Ms("unusual", 3, 121300);
        Ms("noSeconds", 1, 60000);
        int[] values = [0, 3400, 62050, 123006, 130000, 675000, 30000];
        for (int i = 0; i < values.Length; ++i)
            Ms("durations", i + 1, values[i]);

        // A three-song PSID with two inert RTS bytes and song two selected by default.
        byte[] file = new byte[128];
        "PSID"u8.CopyTo(file);
        file[5] = 2;
        file[7] = 124;
        file[15] = 3;
        file[17] = 2;
        file[21] = 2;
        file[125] = 0x10;
        file[126] = file[127] = 0x60;
        SidTune tune = SidTune.Parse(file);
        string hex = Convert.ToHexString(file);
        int[] ms = [2030, 62500, 2030, 123004];
        int[] seconds = [30, 123, 30, 64];
        var loader = new SidTuneLoader();
        if (!loader.Read(file)) throw new InvalidDataException(loader.StatusString);
        const string noSong = "SID DATABASE ERROR: No song selected for retrieving song length.";
        checks.Add(($"t 0 {hex}", "-1", $"{db.LengthMs(loader)}"));
        Error(noSong);
        checks.Add(($"s 0 {hex}", "-1", $"{db.Length(loader)}"));
        Error(noSong);
        for (int song = 0; song <= 3; ++song)
        {
            loader.SelectSong(song);
            checks.Add(($"T {song} {hex}", $"{ms[song]}", $"{db.LengthMs(loader)}"));
            checks.Add(($"S {song} {hex}", $"{seconds[song]}", $"{db.Length(loader)}"));
            checks.Add(($"H {song} {hex}", $"{OldKey} {NewKey}", $"{tune.CreateMd5(song)} {tune.CreateMd5New()}"));
            checks.Add(($"T {song} {hex}", $"{ms[song]}", $"{db.LengthMs(tune, song)}"));
            checks.Add(($"S {song} {hex}", $"{seconds[song]}", $"{db.Length(tune, song)}"));
        }
        if (db.LengthMs((string?)null, 1) != -1 || db.LengthMs(tune, -1) != -1 || db.Length(tune, 4) != -1)
            throw new InvalidOperationException("Invalid song or missing fingerprint was accepted.");

        Open(bad, true);
        Ms("key", 1, -1);
        Error(Corrupt);
        Open(path, true);
        Ms(NewKey, 1, 62500);
        Open(path + ".missing", false);
        Error(OpenFailed);
        Ms(NewKey, 1, -1);
        Error(Unloaded);
        Open(path, true);
        db.Close();
        checks.Add(("C", "1", db.IsOpen ? "0" : "1"));
        Ms(NewKey, 1, -1);

        string[]? reference = exe is null ? null : Query(exe, checks.Select(c => c.Command));
        if (reference != null && reference.Length != checks.Count)
            throw new InvalidDataException("Unexpected number of database reference results.");
        for (int i = 0; i < checks.Count; ++i)
        {
            var (command, expected, actual) = checks[i];
            string native = reference?[i] ?? expected;
            if (native != expected || native != actual)
                throw new InvalidOperationException($"SidDatabase {command}: baseline [{expected}], C++ [{native}], C# [{actual}].");
        }
        Console.WriteLine($"SidDatabase: {checks.Count} matching results.");
    }

    // Optional read-only sweep. Send requests to a local test process as we
    // walk the collection so no library data ends up in the fixtures.
    internal static void Local(string exe, string root)
    {
        string path = Path.Combine(root, "DOCUMENTS", "Songlengths.md5");
        var db = new SidDatabase();
        if (!db.Open(path)) throw new IOException(db.Error);
        var expected = new List<string> { "1" };
        int records = 0, times = 0, psid = 0, rsid = 0, lookups = 0;
        IEnumerable<string> Requests()
        {
            yield return $"O {path}";
            foreach (string line in File.ReadLines(path, Encoding.Latin1))
            {
                if (line.Length <= 33 || line[32] != '=') continue;
                ++records;
                string key = line[..32];
                int count = line[33..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                for (int song = 1; song <= count; ++song)
                {
                    expected.Add(db.LengthMs(key, song).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    yield return $"M {song} {key}";
                    ++times;
                }
            }
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (string file in Directory.EnumerateFiles(root, "*.sid", options))
            {
                byte[] bytes = File.ReadAllBytes(file);
                bool real = bytes.AsSpan().StartsWith("RSID"u8);
                if (real ? rsid >= 64 : psid >= 128 || !bytes.AsSpan().StartsWith("PSID"u8)) continue;
                var tune = SidTune.Parse(bytes);
                string hex = Convert.ToHexString(bytes);
                expected.Add($"{tune.CreateMd5()} {tune.CreateMd5New()}");
                yield return $"H 0 {hex}";
                foreach (int song in new[] { 0, 1, tune.Songs }.Distinct())
                {
                    expected.Add(db.LengthMs(tune, song).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    yield return $"T {song} {hex}";
                    ++lookups;
                }
                if (real) ++rsid;
                else ++psid;
                if (psid >= 128 && rsid >= 64) break;
            }
        }
        string[] actual = Query(exe, Requests());
        int matches = actual.Zip(expected).TakeWhile(pair => pair.First == pair.Second).Count();
        if (matches != expected.Count || matches != actual.Length || times == 0)
            throw new InvalidDataException($"Songlengths sweep failed after {matches} matching responses.");
        Console.WriteLine($"HVSC: {records} records, {times} durations, both keys for {psid} PSID and {rsid} RSID files, " +
            $"{lookups} tune lookups, {actual.Count(s => s == "-1")} missing durations.");
    }

    private static string[] Query(string exe, IEnumerable<string> commands)
    {
        var info = new ProcessStartInfo(Path.GetFullPath(exe))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            CreateNoWindow = true
        };
        using var process = Process.Start(info) ?? throw new IOException("Cannot start database oracle.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        process.StandardInput.AutoFlush = false;
        foreach (string command in commands)
            process.StandardInput.WriteLine(command);
        process.StandardInput.Close();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new IOException($"Database oracle exited with {process.ExitCode}.");
        return output.GetAwaiter().GetResult().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    }
}
