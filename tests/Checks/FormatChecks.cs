// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SidPlayFp;

namespace Checks;

internal static class FormatChecks
{
    internal static readonly MusPlayerImages? Images =
        Environment.GetEnvironmentVariable("SIDPLAYFPNET_MUS") is { Length: > 0 } dir
            ? MusPlayerImages.Load(dir) : null;
    private const string WithoutGuestBaseline = "4DFDEF8B86A0F621DFC7E71C9EBF428F78AD528533F8F8275B31B8F8BF8F93C7";
    private const string Baseline = "0220C6EFBF032363E73C9E9C0C743EF4CFF890658FFD496EEF44C25B2BD03C1D";

    // Three isolated voice probes followed by the Sidplayer halt commands.
    internal static byte[] Mus(byte value) =>
    [
        0x52, 0x53, 4, 0, 4, 0, 4, 0,
        0x10, value, 1, 0x4f, 0x10, 0x12, 1, 0x4f, 0x10, 0x14, 1, 0x4f,
        0x41, 0x42, 0x9d, 0x43, 13, 13, 0x61, 0x7f, 0x5c, 0x22, 0x9d, 13, 13, 0
    ];

    // Tokenized 10 SYS2064, then a 6510 probe driving noise and sampling the raster counter.
    internal static byte[] Prg() =>
    [
        1, 8, 0x0b, 8, 10, 0, 0x9e, 50, 48, 54, 52, 0, 0, 0, 0, 0, 0,
        0x78, 0xa9, 15, 0x8d, 0x18, 0xd4, 0xa9, 0x53, 0x8d, 1, 0xd4,
        0xa9, 0xf0, 0x8d, 6, 0xd4, 0xa9, 0x81, 0x8d, 4, 0xd4,
        0xad, 0x12, 0xd0, 0x8d, 0, 0xd4, 0x4c, 0x25, 0x08
    ];

    internal static byte[] P00()
    {
        byte[] image = [.. new byte[26], .. Prg()];
        "C64File\0PROBE"u8.CopyTo(image);
        return image;
    }

    private sealed record Input(string Name, byte[] Data, string? Other = null, byte[]? Companion = null);
    private static IEnumerable<Input> Cases()
    {
        byte[] mus = Mus(0x11), str = Mus(0x15);
        yield return new("single.mus", mus);
        yield return new("single-str.str", str);
        yield return new("pair.mus", mus, "pair.str", str);
        yield return new("reverse.str", str, "reverse.mus", mus);
        yield return new("fused.sid", [.. mus, .. str]);
        yield return new("alt.prg", mus, "alt.c64", str);
        yield return new("missing.str", str, "missing.mus", Prg());
        yield return new("broken.mus", mus, "broken.str", Prg());
        yield return new("end.mus", mus[..20]);
        yield return new("long.str", [.. str[..20], .. Enumerable.Repeat((byte)65, 50), 0x9d, 66, 13, 0]);
        yield return new("broken-voice.mus", [.. mus[..15], 0, .. mus[16..]]);
        yield return new("raw.prg", Prg());
        yield return new("fix-load.C64", [1, 8, 3, 8, 0x60]);
        yield return new("top.PrG", [0xfe, 0xff, 0xea, 0x60]);
        yield return new("unknown.dat", Prg());
        yield return new("raw.p00", Prg());
        yield return new("tape.P00", P00());
        yield return new("number.p99", P00());
        foreach (string ext in new[] { "d01", "S12", "r00", "U34", "P1", "P0x", "P000" })
            yield return new($"unsupported.{ext}", P00());
        for (int i = 0; i <= 255; ++i)
        {
            byte[] p00 = P00();
            p00[9] = (byte)i;
            yield return new($"petscii{i}.p00", p00);
        }
        for (int v = 1; v <= 5; ++v)
        {
            yield return new($"v{v}.prg", PlayerFiles.Make(v, flags: 0x28));
            if (v > 1) yield return new($"r{v}.sid", PlayerFiles.Make(v, rsid: true));
        }
        byte[] many = PlayerFiles.Make(2, flags: 0x0a);
        many[15] = 67;
        many[18] = 0x80;
        many[16] = 0;
        many[17] = 37;
        yield return new("wrap.sid", many);
        byte[] zero = PlayerFiles.Make(2, flags: 8);
        zero[15] = 0;
        yield return new("zero.sid", zero);
        yield return new("trailer.sid", [.. PlayerFiles.Make(5, flags: 0x428), 0, 0, 1, 2, 0, 0, 3, 4, 0, 0, 5, 6]);
    }

    internal static void Run() => Run(null);

    internal static void Run(string? reference)
    {
        if (reference != null && Images == null)
            throw new InvalidOperationException("The native RAM comparison needs SIDPLAYFPNET_MUS.");
        Validate();
        var directory = Directory.CreateTempSubdirectory("SidPlayFpNet-");
        try
        {
            var names = new List<string>();
            var offsets = new List<int>();
            var guestRam = new List<int>();
            using var result = new MemoryStream();
            using var writer = new BinaryWriter(result, Encoding.Latin1, leaveOpen: true);
            int accepted = 0;
            Directory.CreateDirectory(Path.Combine(directory.FullName, "data"));
            foreach (var item in Cases())
            {
                string name = "data/" + item.Name;
                string path = Path.Combine(directory.FullName, name);
                File.WriteAllBytes(path, item.Data);
                if (item.Other != null) File.WriteAllBytes(Path.Combine(directory.FullName, "data", item.Other), item.Companion!);
                names.Add(name);
                offsets.Add((int)result.Position);
                SidTune tune;
                try { tune = SidTune.Load(path); }
                catch (InvalidDataException) { writer.Write(0); continue; }
                ++accepted;
                writer.Write(1);
                Write(tune, writer);
                if (Images != null && tune.FileType is SidFileType.Mus or SidFileType.MusStr)
                    guestRam.Add((int)result.Position - 65536);
            }
            CheckLoader(reference, directory, names);
            byte[] managed = result.ToArray();
            byte[] expected = reference == null ? managed : Native(reference, directory, names);
            string hash = Convert.ToHexString(SHA256.HashData(expected));
            Console.WriteLine($"Formats: {names.Count} files, {accepted} loaded, {managed.Length} bytes, {hash}");
            if (!managed.AsSpan().SequenceEqual(expected))
            {
                int pos = 0;
                while (pos < Math.Min(managed.Length, expected.Length) && managed[pos] == expected[pos]) ++pos;
                int index = offsets.FindLastIndex(p => p <= pos);
                string Show(byte[] b) => Convert.ToHexString(b.AsSpan(pos, Math.Min(20, b.Length - pos)));
                throw new InvalidOperationException($"{names[index]} offset {pos - offsets[index]}, C# {Show(managed)}, C++ {Show(expected)}");
            }
            if (hash != (Images == null ? WithoutGuestBaseline : Baseline))
                throw new InvalidOperationException("Format reference changed.");
            if (reference != null)
            {
                // Verify the distributable subset directly from the native response.
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                int start = 0;
                foreach (int pos in guestRam)
                {
                    digest.AppendData(expected.AsSpan(start, pos - start));
                    start = pos + 65536;
                }
                digest.AppendData(expected.AsSpan(start));
                if (Convert.ToHexString(digest.GetHashAndReset()) != WithoutGuestBaseline)
                    throw new InvalidOperationException("Public format baseline differs from native data.");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Write(SidTune tune, BinaryWriter writer)
    {
        void Field(string? text)
        {
            writer.Write(text?.Length ?? -1);
            if (text != null) writer.Write(Encoding.Latin1.GetBytes(text));
        }
        Field(tune.Format);
        // Keep only the directory relative to the fixture root.
        Field(tune.DirectoryPath[tune.DirectoryPath.LastIndexOf("data/", StringComparison.Ordinal)..]);
        Field(tune.DataFileName);
        Field(tune.InfoFileName);
        writer.Write(tune.FileLength); writer.Write(tune.C64Data.Length);
        writer.Write((int)tune.LoadAddress); writer.Write((int)tune.InitAddress); writer.Write((int)tune.PlayAddress);
        writer.Write(tune.Songs); writer.Write(tune.StartSong); writer.Write((int)tune.GetSongSpeed(0)); writer.Write((int)tune.Clock);
        writer.Write((int)tune.Compatibility); writer.Write(tune.FixLoad ? 1 : 0); writer.Write(tune.Chips.Count);
        foreach (var chip in tune.Chips)
        {
            writer.Write((int)chip.Address); writer.Write((int)chip.Model); writer.Write((int)chip.Pan);
        }
        writer.Write(tune.InfoStrings.Count);
        foreach (string s in tune.InfoStrings) Field(s);
        writer.Write(tune.Comments.Count);
        foreach (string s in tune.Comments) Field(s);
        Field(tune.CreateMd5()); Field(tune.CreateMd5New());
        writer.Write(tune.C64Data.Span);
        if (tune.FileType is SidFileType.Mus or SidFileType.MusStr)
        {
            if (Images == null) return; // still verify all metadata and both payloads
            tune = tune.WithMusPlayers(Images);
        }
        var ram = new byte[65536];
        Array.Fill(ram, (byte)0xa5);
        tune.PlaceInMemory(ram);
        writer.Write(ram);
    }

    private static void CheckLoader(string? reference, DirectoryInfo directory, List<string> names)
    {
        var commands = new List<string> { "F", "Fdata/missing.sid" };
        void Add(string name, byte[] data)
        {
            string path = "data/" + name;
            File.WriteAllBytes(Path.Combine(directory.FullName, path), data);
            commands.Add("F" + path);
            commands.Add("M" + path);
        }
        foreach (var name in names.Where(name => !name.Contains("/petscii", StringComparison.Ordinal)))
        {
            commands.Add("F" + name);
            commands.Add("M" + name);
        }
        Add("empty.sid", []);
        Add("short.sid", "PSID"u8.ToArray());
        Add("truncated.prg", [1]);
        Add("bad.prg", new byte[65539]);
        Add("v6.sid", PlayerFiles.Make(6));
        Add("unknown.sid", PlayerFiles.Make(1, rsid: true));
        Add("embedded.sid", PlayerFiles.Make(2, flags: 1));
        Add("reloc.sid", PlayerFiles.Make(2, page: 0x10));
        Add("address.sid", PlayerFiles.Make(3, rsid: true, load: 0xa000));
        Add("basic.sid", PlayerFiles.Make(2, rsid: true, flags: 2));
        byte[] invalid = PlayerFiles.Make(2, rsid: true);
        invalid[8] = 1;
        Add("invalid.sid", invalid);
        byte[] reserved = PlayerFiles.Make(5);
        reserved[122] = 0xf3;
        Add("reserved.sid", reserved);
        Add("table.sid", PlayerFiles.Make(5, flags: 0x400)[..130]);
        Add("big.sid", new byte[66687]);
        // Named files may include padding before a short payload. The memory
        // API imposes a separate limit that this otherwise valid file exceeds.
        byte[] padded = [.. PlayerFiles.Make(2)[..124], .. new byte[65535 - 124], .. PlayerFiles.Make(2)[124..]];
        padded[6] = padded[7] = 0xff;
        Add("padded.sid", padded);
        Add("custom.mus", Mus(1));
        File.WriteAllBytes(Path.Combine(directory.FullName, "data/custom.aux"), Mus(2));
        commands.Add("Xdata/custom.mus");
        commands.Add("Fdata/custom.mus");
        commands.Add("F");

        var loader = new SidTuneLoader();
        using var result = new MemoryStream();
        using var writer = new BinaryWriter(result, Encoding.Latin1, leaveOpen: true);
        var offsets = new List<int>();
        void Field(string? text)
        {
            writer.Write(text?.Length ?? -1);
            if (text != null) writer.Write(Encoding.Latin1.GetBytes(text));
        }
        void Selection()
        {
            writer.Write(loader.CurrentSong);
            writer.Write((int)loader.SongSpeed);
            writer.Write((int)loader.ClockSpeed);
        }
        foreach (string command in commands)
        {
            offsets.Add((int)result.Position);
            string path = Path.Combine(directory.FullName, command[1..]);
            loader.SetFileNameExtensions(command[0] == 'X' ? [".aux"] : null);
            bool ok = command[0] == 'M' ? loader.Read(File.ReadAllBytes(path))
                : loader.Load(command.Length == 1 ? null : path);
            if (ok != loader.Status) throw new InvalidOperationException("Inconsistent loader status.");
            writer.Write(loader.Status ? 1 : 0);
            Field(loader.StatusString);
            var info = loader.GetInfo();
            writer.Write(info != null ? 1 : 0);
            if (info == null)
            {
                writer.Write(loader.SelectSong(1)); writer.Write(loader.PlaceInMemory([]) ? 1 : 0);
                Field(loader.CreateMd5New()); Field(loader.CreateMd5());
                if (!loader.C64Data.IsEmpty) throw new InvalidOperationException("Stale tune data after reset.");
                continue;
            }
            Selection();
            Field(info.DataFileName); Field(info.InfoFileName);
            Field(loader.CreateMd5New()); Selection();
            Field(loader.CreateMd5()); Selection();
            foreach (int song in new[] { 1, 2, 33, 256, 257, 0 })
            {
                writer.Write(loader.SelectSong(song));
                if (loader.GetInfo(song) != info) throw new InvalidOperationException("Song selection replaced the file.");
                Selection();
                writer.Write(info.GetSongLength(song));
            }
            foreach (int i in new[] { 0, 1, 2, 16 })
            {
                var chip = info.GetChip(i);
                writer.Write((int)chip.Address); writer.Write((int)chip.Model); writer.Write((int)chip.Pan);
                Field(info.GetInfoString(i)); Field(info.GetCommentString(i));
            }
        }
        byte[] managed = result.ToArray();
        byte[] expected = reference == null ? managed : Native(reference, directory, commands, loader: true);
        string hash = Convert.ToHexString(SHA256.HashData(expected));
        Console.WriteLine($"Tune loader: {commands.Count} commands, {expected.Length} bytes, {hash}");
        if (!managed.AsSpan().SequenceEqual(expected))
        {
            int pos = managed.AsSpan().CommonPrefixLength(expected);
            int index = offsets.FindLastIndex(p => p <= pos);
            string Show(byte[] b) => Convert.ToHexString(b.AsSpan(pos, Math.Min(24, b.Length - pos)));
            throw new InvalidOperationException($"{commands[index]} offset {pos - offsets[index]}, C# {Show(managed)}, C++ {Show(expected)}");
        }
        if (hash != "ED2600894566D0199A82E86A8FC4672E4EF73CEFBD1AD022120856DD11A060AC")
            throw new InvalidOperationException("Loader reference changed.");
    }

    private static byte[] Native(string reference, DirectoryInfo directory, List<string> names, bool loader = false)
    {
        var start = new ProcessStartInfo(Path.GetFullPath(reference))
        {
            WorkingDirectory = directory.FullName, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (loader) start.ArgumentList.Add("--loader");
        using var p = Process.Start(start) ?? throw new InvalidOperationException("Unable to start C++ file loader.");
        using var result = new MemoryStream();
        var output = p.StandardOutput.BaseStream.CopyToAsync(result);
        var errors = p.StandardError.ReadToEndAsync();
        foreach (var name in names) p.StandardInput.WriteLine(name);
        p.StandardInput.Close();
        if (!p.WaitForExit(90000)) { p.Kill(); throw new TimeoutException(reference); }
        output.GetAwaiter().GetResult();
        if (p.ExitCode != 0) throw new InvalidOperationException($"C++ loader exit {p.ExitCode}: {errors.Result}");
        return result.ToArray();
    }

    private static void Validate()
    {
        static void Reject(Action run)
        {
            try { run(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Expected invalid input to be rejected.");
        }
        for (int n = 0; n <= 28; n++) Reject(() => SidTune.ParseP00(P00().AsSpan(0, n)));
        Reject(() => SidTune.Parse(Prg()));
        Reject(() => SidTune.ParsePrg([1, 8]));
        Reject(() => SidTune.ParsePrg(new byte[65539]));
        Reject(() => SidTune.ParseMus(Mus(1), [1, 2]));
        Reject(() => SidTune.ParseMus([.. Mus(1), .. new byte[65536]]));
        byte[] ram = new byte[65536];
        Reject(() => SidTune.ParsePrg([255, 255, 1, 2]).PlaceInMemory(ram));
        if (ram.AsSpan().ContainsAnyExcept((byte)0)) throw new InvalidOperationException("Partial write on failure.");
        SidTune pair = SidTune.Load("one:test.mus", s => s.EndsWith(".mus", StringComparison.Ordinal) ? Mus(1) :
            s.EndsWith(".aux", StringComparison.Ordinal) ? Mus(2) : null, [".aux"], separatorIsSlash: true);
        if (pair.DataFileName != "one:test.mus" || pair.InfoFileName != "one:test.aux" ||
            pair.FileType != SidFileType.MusStr || pair.Chips[1].Address != 0xd500 ||
            !pair.C64Data.Span.SequenceEqual(SidTune.ParseMus(Mus(1), Mus(2)).C64Data.Span))
            throw new InvalidOperationException("Companion loader failed.");
        try { pair.PlaceInMemory(ram); throw new Exception("Missing MUS images were accepted."); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("WithMusPlayers")) { }
        if (ram.AsSpan().ContainsAnyExcept((byte)0)) throw new InvalidOperationException("Partial MUS placement.");
        byte[] image = new byte[4098];
        image[1] = 0xe0;
        image[0xc6f] = 0xa2;
        image[0xc71] = 0xa0;
        Reject(() => new MusPlayerImages(image, image));
        var right = (byte[])image.Clone();
        right[1] = 0xf0;
        var players = new MusPlayerImages(image, right);
        Array.Clear(image);
        pair.WithMusPlayers(players).PlaceInMemory(ram);
        if (ram[0xec6d] != 0xa2 || ram[0xec6e] != 2 || ram[0xec70] != 9 ||
            ram[0xfc6e] != Mus(1).Length + 2 || ram[0xfc70] != 9)
            throw new InvalidOperationException("MUS patch offsets or image ownership changed.");
        byte[] data = PlayerFiles.Make(2);
        SidTune tune = SidTune.Parse(data);
        var key = tune.CreateMd5New();
        data[22]++;
        var other = SidTune.Parse(data);
        if (key == null || tune.CreateMd5New() != key || other.CreateMd5New() == key || tune.CreateMd5() != other.CreateMd5())
            throw new InvalidOperationException("Fingerprint input range or ownership changed.");
    }
}
