// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SidPlayFp;

namespace Checks;

internal static class HvscAudio
{
    private sealed record Entry(string Path, int Requested, string Engine, string Input, HvscOracle.Measurement Result);
    private sealed record Job(string Path, int Song);
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private sealed class Stats
    {
        public int Total, Match, Silent, Mismatch, Other, Skipped;
        public long Frames, Values;
        public void Add(HvscOracle.Measurement result, bool skipped)
        {
            Total++;
            if (skipped) Skipped++;
            if (result.Outcome == "Match")
            {
                Match++;
                if (result.Peak == 0) Silent++;
                Frames += result.Frames;
                Values += result.Values;
            }
            else if (result.Outcome == "Mismatch") Mismatch++;
            else Other++;
        }
        public override string ToString() =>
            $"match={Match}/{Total} mismatch={Mismatch} other={Other} silent={Silent} resumed={Skipped} frames={Frames} values={Values} seconds={Frames / 48000.0:F2}";
    }

    private static IEnumerable<Job> Files(string root, string? plan)
    {
        if (plan != null)
        {
            foreach (var line in File.ReadLines(plan))
            {
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
                string[] fields = line.Split('\t');
                string path = fields[0].Replace('\\', '/');
                int song = fields.Length == 1 ? 0 : int.Parse(fields[1]);
                if (fields.Length > 2 || song is < 0 or > 256 || path.Contains(':') ||
                    path.Split('/').Any(part => part is "." or ".." or "") ||
                    !path.EndsWith(".sid", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Expected a relative SID path and optional tab-separated song number.");
                yield return new Job(path, song);
            }
            yield break;
        }
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = false
        };
        // A short prefix should sample the collection, not one directory.
        foreach (var file in Directory.EnumerateFiles(root, "*.sid", options)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .OrderBy(f => Digest(Encoding.UTF8.GetBytes(f)), StringComparer.Ordinal))
            yield return new Job(file, 0);
    }

    internal static int Run(string[] args)
    {
        if (args.Length < 4 || !BitConverter.IsLittleEndian)
        {
            Console.Error.WriteLine("Checks --hvsc-audio reference root report-dir [--roms kernal basic chars] " +
                "[--plan file.tsv | --all-songs] [--blocks n | --seconds n | --songlengths] [--budget n] [--workers n] [--limit n] [--offset n] [--timeout seconds] [--engine both|fp|lite]");
            return 2;
        }
        string reference = Path.GetFullPath(args[1]), root = Path.GetFullPath(args[2]), output = Path.GetFullPath(args[3]);
        int workers = 2, limit = int.MaxValue, offset = 0, timeout = 300, budget = 8000;
        uint target = 0;
        bool allSongs = false, byLength = false;
        string? plan = null;
        string[] roms = [];
        SidEngine[] engines = [SidEngine.ReSidFp, SidEngine.SidLite];
        for (int i = 4; i < args.Length; i++)
        {
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException("Missing option value.");
            int Number(int min, int max)
            {
                int n = int.Parse(Next());
                if (n < min || n > max) throw new ArgumentOutOfRangeException(args[i - 1]);
                return n;
            }
            switch (args[i])
            {
                case "--workers": workers = Number(1, 32); break;
                case "--limit": limit = Number(1, int.MaxValue); break;
                case "--offset": offset = Number(0, int.MaxValue); break;
                case "--timeout": timeout = Number(1, 86400); break;
                case "--budget": budget = Number(1, 12000); break;
                case "--all-songs": allSongs = true; break;
                case "--songlengths" when target == 0: byLength = true; break;
                case "--seconds" when target == 0 && !byLength: target = 0x80000000u | (uint)Number(1, 43200) * 48000; break;
                case "--blocks" when target == 0 && !byLength: target = (uint)Number(1, int.MaxValue); break;
                case "--plan": plan = Next(); break;
                case "--engine":
                    engines = Next() switch
                    {
                        "both" => [SidEngine.ReSidFp, SidEngine.SidLite],
                        "fp" => [SidEngine.ReSidFp],
                        "lite" => [SidEngine.SidLite],
                        _ => throw new ArgumentException("Expected both, fp or lite.")
                    }; break;
                case "--roms": roms = [Path.GetFullPath(Next()), Path.GetFullPath(Next()), Path.GetFullPath(Next())]; break;
                default: throw new ArgumentException($"Unknown or conflicting option {args[i]}.");
            }
        }
        if (plan != null && allSongs) throw new ArgumentException("Use --plan or --all-songs.");
        SidDatabase? database = null;
        string? lengths = null;
        if (byLength)
        {
            string path = Path.Combine(root, "DOCUMENTS", "Songlengths.md5");
            database = new SidDatabase();
            if (!database.Open(path)) throw new InvalidDataException(database.Error);
            lengths = Digest(File.ReadAllBytes(path));
        }
        else if (target == 0) target = 0x80000000u | 48000;
        PlaybackOptions cfg = new() { Stereo = true, SampleRate = 48000, PowerOnDelay = 0 };
        if (roms.Length > 0) cfg = cfg with
        {
            KernalRom = File.ReadAllBytes(roms[0]), BasicRom = File.ReadAllBytes(roms[1]),
            CharacterRom = File.ReadAllBytes(roms[2])
        };
        cfg.Validate();
        if (roms.Length > 0 && (cfg.KernalRom.IsEmpty || cfg.BasicRom.IsEmpty || cfg.CharacterRom.IsEmpty))
            throw new InvalidDataException("Empty ROM.");
        var jobs = Files(root, plan).Distinct().Skip(offset).Take(limit).ToArray();
        if (jobs.Length == 0) throw new ArgumentException("No SID files selected.");
        var settings = new
        {
            Version = 2, Songlengths = lengths, Rate = cfg.SampleRate, cfg.Stereo, cfg.PowerOnDelay, Budget = budget,
            Blocks = target >> 31 == 0 ? target : 0, MinimumFrames = target >> 31 != 0 ? target & 0x7fffffffu : 0,
            Reference = Digest(File.ReadAllBytes(reference)), Roms = roms.Select(p => Digest(File.ReadAllBytes(p))).ToArray(),
            Assemblies = new[] { typeof(HvscAudio), typeof(SidPlayer), typeof(ReSidFp.Sid) }
                .Select(t => t.Module.ModuleVersionId).ToArray(),
            Runtime = Environment.Version.ToString(), VectorBytes = System.Numerics.Vector<byte>.Count,
            Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString()
        };

        Directory.CreateDirectory(output);
        string settingsPath = Path.Combine(output, "settings.json"), journal = Path.Combine(output, "cases.jsonl");
        using var exclusive = File.Open(Path.Combine(output, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string config = JsonSerializer.Serialize(settings);
        if (!File.Exists(settingsPath) && !File.Exists(journal)) File.WriteAllText(settingsPath, config);
        if (!File.Exists(settingsPath) || File.ReadAllText(settingsPath) != config)
            throw new InvalidOperationException("Build, reference, ROMs or render settings changed. Use a new report directory.");

        var completed = new Dictionary<(string, int, string), Entry>();
        if (File.Exists(journal))
        {
            foreach (string line in File.ReadLines(journal))
            {
                if (line.Length == 0) continue;
                try
                {
                    if (JsonSerializer.Deserialize<Entry>(line) is not { Result: not null } e)
                        throw new JsonException();
                    completed[(e.Path, e.Requested, e.Engine)] = e;
                }
                catch (JsonException) { Console.Error.WriteLine("Ignoring an incomplete journal entry."); }
            }
        }
        using var log = new StreamWriter(journal, true, new UTF8Encoding(false)) { AutoFlush = true };
        // Separate a partial last line left by an interrupted process from the next record.
        if (log.BaseStream.Length != 0)
        {
            using var tail = File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            tail.Seek(-1, SeekOrigin.End);
            if (tail.ReadByte() != '\n') log.WriteLine();
        }
        var stats = engines.ToDictionary(e => e, _ => new Stats());
        var clock = Stopwatch.StartNew();
        var gate = new Lock();
        int done = 0, total = jobs.Length;
        long lastUpdate = 0;
        Console.WriteLine($"Jobs={jobs.Length} engines={engines.Length} workers={workers} {config}");
        void Report()
        {
            Console.WriteLine($"jobs={done}/{total} elapsed={clock.Elapsed.TotalSeconds:F1}s");
            foreach (var pair in stats) Console.WriteLine($"{pair.Key} {pair.Value}");
            lastUpdate = clock.ElapsedMilliseconds;
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        string stopFile = Path.Combine(output, "stop");
        bool Stopping() => stop.IsCancellationRequested || File.Exists(stopFile);
        void Record(Job job, string input, SidEngine engine, HvscOracle.Measurement result, bool skip = false)
        {
            lock (gate)
            {
                if (!skip) log.WriteLine(JsonSerializer.Serialize(new Entry(job.Path, job.Song, engine.ToString(), input, result)));
                stats[engine].Add(result, skip);
                if (result.Outcome != "Match") Console.Error.WriteLine($"{job.Path} song={job.Song} {engine} {result}");
                if (clock.ElapsedMilliseconds - lastUpdate > 15000) Report();
            }
        }

        void Error(Job job, string input, string detail)
        {
            foreach (var engine in engines)
                Record(job, input, engine, new("Error", job.Song, 0, 0, 0, 0, false, 0, detail));
        }

        bool RunFile(Job job, HvscOracle oracle)
        {
            if (Stopping()) return false;
            byte[] data;
            string input = "";
            SidTune? tune = null;
            try
            {
                using var file = File.OpenRead(Path.Combine(root, job.Path));
                if (file.Length > 1024 * 1024) throw new InvalidDataException("SID exceeds probe capacity.");
                data = new byte[(int)file.Length];
                file.ReadExactly(data);
                input = Digest(data);
                if (allSongs || byLength) tune = SidTune.Parse(data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                Error(job, input, ex.Message);
                return true;
            }

            int last = allSongs ? tune!.Songs : job.Song;
            for (int song = allSongs ? 1 : job.Song; song <= last; ++song)
            {
                Job current = job with { Song = song };
                uint requested = target;
                if (database != null)
                {
                    int ms;
                    lock (gate) ms = database.LengthMs(tune!, song);
                    if (ms is <= 0 or > int.MaxValue / 48)
                    {
                        Error(current, input, "Missing, invalid or unsupported song duration.");
                        continue;
                    }
                    requested = 0x80000000u | (uint)ms * 48;
                }
                foreach (var engine in engines)
                {
                    if (Stopping()) return false;
                    completed.TryGetValue((job.Path, song, engine.ToString()), out var prior);
                    bool skip = prior?.Input == input && prior.Result is { Outcome: "Match", Frames: > 0, Values: > 0 }
                        && ((requested >> 31) == 0 ? prior.Result.Blocks == requested : prior.Result.Frames >= (requested & 0x7fffffffu));
                    var result = skip ? prior!.Result : oracle.Compare(data, song, cfg with { Engine = engine }, requested);
                    Record(current, input, engine, result, skip);
                }
            }
            return true;
        }

        try
        {
            Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = workers },
                () => new HvscOracle(reference, roms, timeout, budget),
                (job, loop, oracle) =>
                {
                    if (RunFile(job, oracle)) { lock (gate) ++done; }
                    else loop.Stop();
                    return oracle;
                }, oracle => oracle.Dispose());
        }
        finally { Console.CancelKeyPress -= cancel; }
        Report();
        return done != total ? 2 : stats.Values.Any(s => s.Match != s.Total) ? 1 : 0;
    }
}
