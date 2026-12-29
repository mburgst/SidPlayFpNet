// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.CompilerServices;
using System.Text.Json;
using SidPlayFp;

namespace Checks;

internal static class HvscAudioChecks
{
    private sealed record Entry(string Engine, string Input, HvscOracle.Measurement Result);

    internal static void Run(string reference)
    {
        var temp = Directory.CreateTempSubdirectory("sid-hvsc-");
        try
        {
            string root = temp.CreateSubdirectory("collection").FullName;
            string file = Path.Combine(root, "Probe.SID");
            string output = Path.Combine(temp.FullName, "report");
            string plan = Path.Combine(temp.FullName, "plan.tsv");
            string stop = Path.Combine(output, "stop");
            int Compare(params string[] options) => HvscAudio.Run(
                ["--hvsc-audio", reference, root, output, "--workers", "1", "--seconds", "1", .. options]);
            Entry[] Journal() => File.ReadLines(Path.Combine(output, "cases.jsonl"))
                .Where(line => line.Length != 0).Select(line => JsonSerializer.Deserialize<Entry>(line)!).ToArray();

            File.WriteAllBytes(file, PlayerFiles.Make(2));
            // The synthetic tune selects a 6581. Force only the managed side
            // to 8580, then verify the next request starts from a clean state.
            using (var probe = new HvscOracle(reference, [], 120, 8000))
            {
                var input = File.ReadAllBytes(file);
                foreach (var engine in new[] { SidEngine.ReSidFp, SidEngine.SidLite })
                {
                    var config = new PlaybackOptions { Engine = engine, Stereo = true };
                    var different = probe.Compare(input, 1, config with { ForceSidModel = true }, 12);
                    Check(different.Outcome == "Mismatch" && different.Detail!.StartsWith("SID0 frame=", StringComparison.Ordinal));
                    Check(probe.Compare(input, 1, config, 12).Outcome == "Match");
                }
                input[126] = 0x02; // Halt the 6510 on the first instruction of the init routine.
                Check(probe.Compare(input, 1, new() { Stereo = true }, 12).Outcome == "BothHalted");
            }
            Check(Compare() == 0);
            var first = Journal();
            Check(first.Length == 2 && first.Select(e => e.Engine).ToHashSet().SetEquals(["ReSidFp", "SidLite"]));
            Check(first.All(e => e.Result is { Outcome: "Match", Song: 1, Frames: >= 48000, Peak: > 0 }
                && e.Result.Values == e.Result.Frames * 3));
            Check(Compare() == 0 && Journal().SequenceEqual(first));
            Reject<InvalidOperationException>(() => Compare("--budget", "4000"));

            var docs = Directory.CreateDirectory(Path.Combine(root, "DOCUMENTS"));
            string key = SidTune.Parse(File.ReadAllBytes(file)).CreateMd5New()!;
            string lengths = Path.Combine(docs.FullName, "Songlengths.md5");
            string timed = Path.Combine(temp.FullName, "timed");
            File.WriteAllText(lengths, $"[Database]\n{key}=0:00.250 0:00.500 0:01\n");
            int Catalogue() => HvscAudio.Run(["--hvsc-audio", reference, root, timed, "--all-songs", "--songlengths"]);
            Check(Catalogue() == 0);
            var songs = File.ReadLines(Path.Combine(timed, "cases.jsonl")).Select(line =>
                JsonSerializer.Deserialize<Entry>(line)!.Result).ToArray();
            Check(songs.Length == 6 && songs.Select(s => s.Song).SequenceEqual([1, 1, 2, 2, 3, 3]));
            foreach (var song in songs)
            {
                int minimum = 12000 << (song.Song - 1);
                Check(song.Frames >= minimum && song.Frames < minimum + 960);
            }
            File.AppendAllText(lengths, "\n");
            Reject<InvalidOperationException>(() => Catalogue());

            // Same path, new bytes. Count both raw SID streams, FM and the stereo mix.
            File.WriteAllBytes(file, PlayerFiles.Make(5, flags: 0x824, chips: 2, fm: true));
            File.WriteAllText(stop, "");
            Check(Compare() == 2 && Journal().SequenceEqual(first));
            File.Delete(stop);
            Check(Compare() == 0);
            var changed = Journal().Skip(first.Length).ToArray();
            Check(changed.Length == 2 && changed.All(e => e.Input != first[0].Input
                && e.Result is { Outcome: "Match", Chips: 2, Fm: true, Frames: >= 48000 }
                && e.Result.Values == e.Result.Frames * 5));

            File.WriteAllText(plan, "Probe.SID\t2\nProbe.SID\t2\n");
            Check(Compare("--plan", plan, "--engine", "lite") == 0);
            var selected = Journal();
            Check(selected.Length == 5 && selected[^1] is { Engine: "SidLite", Result.Song: 2 });
            File.WriteAllText(plan, "../Probe.SID\n");
            Reject<InvalidDataException>(() => Compare("--plan", plan));

            File.WriteAllText(plan, "Probe.SID\t4\nmissing.sid\n");
            Check(Compare("--plan", plan, "--engine", "lite") == 1);
            Check(Journal().TakeLast(2).All(e => e.Result.Outcome == "Error"));

            // A shared load failure is neither a PCM match nor resumable success.
            File.WriteAllBytes(file, "PSID"u8);
            Check(Compare("--engine", "fp") == 1 && Compare("--engine", "fp") == 1);
            var failed = Journal().Skip(selected.Length + 2).ToArray();
            Check(failed.Length == 2 && failed.All(e => e.Result.Outcome == "BothRejected"));
        }
        finally { temp.Delete(true); }
    }

    private static void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? expression = null)
    {
        if (!ok) throw new InvalidOperationException(expression);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
