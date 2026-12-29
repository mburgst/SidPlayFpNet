// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libsidplayfp v3.3.0 src/utils/STILview/{stil.cpp,stil.h,stildefs.h}.
// Copyright 1998, 2002 by LaLa <LaLa@C64.org>
// Copyright 2012-2015 Leandro Nini <drfiemost@users.sourceforge.net>
// Distributed without warranty. See the accompanying GNU General Public License.

using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace SidPlayFp;

public enum StilField { All, Name, Author, Title, Artist, Comment }

/// <summary>Numeric values match STILview's STILerror.</summary>
public enum StilError
{
    None, BugOpen, WrongDir, NotInStil, NotInBug, WrongEntry,
    Critical = 10, BaseDirLength, StilOpen, NoEol, NoStilDirs, NoBugDirs
}

/// <summary>
/// STILview reader for the HVSC's STIL.txt and optional BUGlist.txt.
/// Call <see cref="SetBaseDir"/> before querying. Paths in the catalog start
/// with a slash. Results preserve the field labels, indentation, and Latin-1
/// bytes, with LF line endings. A missing result is null. Each instance has
/// its own last error and three independent single-entry caches.
/// </summary>
public sealed partial class Stil
{
    private const float FieldVersion = 2.59f;
    private const string Banner =
        "STILView v3.00\n" +
        "\tCopyright (C) 1998, 2002 by LaLa (LaLa@C64.org)\n" +
        "\tCopyright (C) 2012-2015 by Leandro Nini <drfiemost@users.sourceforge.net>\n";

    private readonly string stilPath, bugsPath;
    private string? baseDir;
    private string version = Banner;
    private float stilVersion;
    private Dictionary<string, int> stilDirs = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> bugDirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Cache entry = new(), bug = new(), global = new();

    private sealed class Cache
    {
        public string? Path;
        public string? Text;
        public void Clear() => Path = Text = null;
    }

    /// <summary>Both file paths are relative to the HVSC root.</summary>
    public Stil(string stilPath = "/DOCUMENTS/STIL.txt", string bugsPath = "/DOCUMENTS/BUGlist.txt")
    {
        this.stilPath = stilPath.Replace('\\', '/').TrimStart('/');
        this.bugsPath = bugsPath.Replace('\\', '/').TrimStart('/');
    }

    /// <summary>Write lookup and indexing diagnostics to standard error.</summary>
    public bool Debug { get; set; }
    public StilError Error { get; private set; }
    public bool HasCriticalError => Error >= StilError.Critical;
    public string ErrorString => Error switch
    {
        StilError.None => "No error.",
        StilError.BugOpen => "Failed to open BUGlist.txt.",
        StilError.WrongDir => "Base dir path is not the HVSC base dir path.",
        StilError.NotInStil => "The entry was not found in STIL.txt.",
        StilError.NotInBug => "The entry was not found in BUGlist.txt.",
        StilError.WrongEntry => "A section-global comment was asked for in the wrong way.",
        StilError.Critical => "CRITICAL ERROR",
        StilError.BaseDirLength => "Incorrect HVSC base dir length!",
        StilError.StilOpen => "Failed to open STIL.txt!",
        StilError.NoEol => "Failed to determine EOL from STIL.txt!",
        StilError.NoStilDirs => "No STIL sections were found in STIL.txt!",
        StilError.NoBugDirs => "No STIL sections were found in BUGlist.txt!",
        _ => ""
    };

    // As in STILview, version queries clear the last error.
    public string Version { get { Error = StilError.None; return version; } }
    public float VersionNumber { get { Error = StilError.None; return 3f; } }
    public float StilVersionNumber { get { Error = StilError.None; return stilVersion; } }

    /// <summary>
    /// Index the catalog. A failed load preserves the last usable index.
    /// A missing or empty BUGlist reports BugOpen but still returns true.
    /// </summary>
    public bool SetBaseDir(string path)
    {
        Error = StilError.None;
        if (string.IsNullOrEmpty(path)) return Fail(StilError.BaseDirLength);
        string root = path.Replace('\\', '/').TrimEnd('/');
        if (Debug) Console.Error.WriteLine($"STIL indexing {root}");
        var data = ReadFile(root, stilPath);
        if (data is null) return Fail(StilError.StilOpen);
        int newline = data.AsSpan().IndexOfAny((byte)'\n', (byte)'\r');
        if (newline < 0) return Fail(StilError.NoEol);

        var dirs = Index(data, data[newline], false, out float? number);
        if (dirs.Count == 0) return Fail(StilError.NoStilDirs);
        var bugs = Index(ReadFile(root, bugsPath), data[newline], true, out _);
        if (bugs.Count == 0) Error = StilError.BugOpen;

        baseDir = root;
        stilDirs = dirs;
        bugDirs = bugs;
        stilVersion = number ?? 0;
        version = number.HasValue
            ? Banner + "SID Tune Information List (STIL) v" + stilVersion.ToString("F2", CultureInfo.InvariantCulture) + "\n"
            : Banner;
        entry.Clear();
        bug.Clear();
        global.Clear();
        if (Debug) Console.Error.WriteLine($"STIL sections {dirs.Count}, BUGlist sections {bugs.Count}");
        return true;
    }

    private bool Fail(StilError error)
    {
        Error = error;
        if (Debug) Console.Error.WriteLine(ErrorString);
        return false;
    }

    private static byte[]? ReadFile(string root, string path)
    {
        try { return File.ReadAllBytes(root + "/" + path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    // STIL starts each section with "### ". BUGlist has no section markers.
    // Index byte offsets, retaining only the first entry of each directory.
    private static Dictionary<string, int> Index(ReadOnlySpan<byte> data, byte eol, bool bugs, out float? number)
    {
        var dirs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        number = null;
        bool first = bugs;
        foreach (var range in data.Split(eol))
        {
            var line = data[range];
            int offset = range.Start.Value;
            if (eol == '\r' && !line.IsEmpty && line[0] == '\n')
            {
                line = line[1..];
                offset++;
            }
            if (!bugs && number.GetValueOrDefault() == 0 && line.StartsWith("#  STIL v"u8))
            {
                Utf8Parser.TryParse(line[9..].TrimStart((byte)' '), out double parsed, out _);
                number = (float)parsed;
            }
            if (!first && line.StartsWith("### "u8)) first = true;
            if (!first || line.IsEmpty || line[0] != '/') continue;
            dirs.TryAdd(Encoding.Latin1.GetString(line[..(line.LastIndexOf((byte)'/') + 1)]), offset);
            first = bugs;
        }
        return dirs;
    }

    /// <summary>
    /// Tune 0 selects the whole entry or its file-level comment. Positive
    /// numbers select individual tunes. Before STIL 2.59 all queries select
    /// the complete entry.
    /// </summary>
    public string? GetEntry(string path, int tuneNo = 0, StilField field = StilField.All) =>
        Lookup(entry, path, false, tuneNo, field);
    public string? GetAbsEntry(string path, int tuneNo = 0, StilField field = StilField.All) =>
        Lookup(entry, path, true, tuneNo, field);
    public string? GetBug(string path, int tuneNo = 0) => Lookup(bug, path, false, tuneNo, StilField.All);
    public string? GetAbsBug(string path, int tuneNo = 0) => Lookup(bug, path, true, tuneNo, StilField.All);
    public string? GetGlobalComment(string path) => Lookup(global, path, false, 0, StilField.All);
    public string? GetAbsGlobalComment(string path) => Lookup(global, path, true, 0, StilField.All);

    private string? Lookup(Cache cache, string path, bool absolute, int tune, StilField field)
    {
        Error = StilError.None;
        bool bugs = cache == bug;
        if (Debug) Console.Error.WriteLine($"STIL {(bugs ? "BUGlist" : "entry")} {path} #{tune} {field}");
        if (baseDir is null)
        {
            Fail(bugs ? StilError.BugOpen : StilError.StilOpen);
            return null;
        }
        if (absolute)
        {
            path = path.Replace('\\', '/');
            if (!path.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
            {
                Fail(StilError.WrongDir);
                return null;
            }
            path = path[baseDir.Length..];
        }
        if (cache == global)
        {
            int slash = path.LastIndexOf('/');
            if (slash < 0)
            {
                Fail(StilError.WrongDir);
                return null;
            }
            path = path[..(slash + 1)];
        }
        if (cache == entry && path.EndsWith('/'))
        {
            Fail(StilError.WrongEntry);
            return null;
        }

        // Version 2.59 supports individual fields but still matches legacy
        // paths with the tune number appended on the same line.
        bool legacy = stilVersion <= FieldVersion;
        if (cache.Path is null || !Matches(cache.Path, path, legacy))
        {
            try
            {
                using var stream = File.OpenRead(baseDir + "/" + (bugs ? bugsPath : stilPath));
                var text = ReadEntry(stream, path, bugs ? bugDirs : stilDirs, legacy, out var header);
                cache.Path = header ?? path;
                cache.Text = text;
                if (header is null) Fail(bugs ? StilError.NotInBug : StilError.NotInStil);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Fail(bugs ? StilError.BugOpen : StilError.StilOpen);
                return null;
            }
        }

        if (cache.Text is null || cache == global || stilVersion < FieldVersion) return cache.Text;
        return GetField(cache.Text, tune, field);
    }

    private static bool Matches(string header, string path, bool prefix) => prefix
        ? header.StartsWith(path, StringComparison.OrdinalIgnoreCase)
        : header.Equals(path, StringComparison.OrdinalIgnoreCase);

    private static string? ReadEntry(FileStream stream, string path, Dictionary<string, int> dirs,
                                     bool legacy, out string? header)
    {
        header = null;
        string directory = path[..(path.LastIndexOf('/') + 1)];
        if (!dirs.TryGetValue(directory, out int offset)) return null;

        stream.Position = offset;
        using var reader = new StreamReader(stream, Encoding.Latin1, detectEncodingFromByteOrderMarks: false);
        while (reader.ReadLine() is { } line)
        {
            if (!line.StartsWith('/')) continue;
            if (!line.StartsWith(directory, StringComparison.OrdinalIgnoreCase)) break;
            if (!Matches(line, path, legacy && !path.EndsWith('/'))) continue;
            header = line;
            var text = new StringBuilder();
            while (reader.ReadLine() is { Length: > 0 } content)
                text.Append(content).Append('\n');
            return text.Length == 0 ? null : text.ToString();
        }
        return null;
    }
}
