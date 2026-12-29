// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2022 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2007-2010 Antti Lankila
// Copyright 2000-2001 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0 src/utils/SidDatabase.h and .cpp.
// Distributed without warranty. See the accompanying GNU General Public License.

namespace SidPlayFp;

/// <summary>Reads HVSC Songlengths.md5 and the earlier Songlengths.txt database.</summary>
public sealed class SidDatabase
{
    private const string Corrupt = "SID DATABASE ERROR: Database seems to be corrupt.";
    private const string NotLoaded = "SID DATABASE ERROR: Songlength database not loaded.";
    private const string NoSong = "SID DATABASE ERROR: No song selected for retrieving song length.";
    private const string LoadFailed = "SID DATABASE ERROR: Unable to load the songlength database.";
    private IniParser? parser;

    public bool IsOpen => parser != null;

    /// <summary>Last error reported. Successful calls preserve it, as in libsidplayfp.</summary>
    public string Error { get; private set; } = NotLoaded;

    /// <summary>Replace the database. The source file is closed before this returns.</summary>
    public bool Open(string path)
    {
        Close();
        try
        {
            parser = new IniParser(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Error = LoadFailed;
            return false;
        }
    }

    public void Close() => parser = null;

    /// <summary>Look up the loader's active song. A missing selection returns -1.</summary>
    public int LengthMs(SidTuneLoader loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return loader.CurrentSong == 0 ? Fail(NoSong) : LengthMs(loader.CreateMd5New(), loader.CurrentSong);
    }

    /// <summary>Legacy whole seconds for the loader's active song. A missing selection returns -1.</summary>
    public int Length(SidTuneLoader loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return loader.CurrentSong == 0 ? Fail(NoSong) : Length(loader.CreateMd5(), loader.CurrentSong);
    }

    /// <summary>Use the full-file fingerprint. Song zero selects the tune's start song.</summary>
    public int LengthMs(SidTune tune, int song = 0)
    {
        ArgumentNullException.ThrowIfNull(tune);
        if (song == 0)
            song = tune.StartSong;
        if (song < 1 || song > tune.Songs)
            return Fail(NoSong);
        return LengthMs(tune.CreateMd5New(), song);
    }

    /// <summary>
    /// Use the legacy fingerprint and return whole seconds. Song zero selects the start song.
    /// The upstream seconds API truncates a failed lookup to zero.
    /// </summary>
    public int Length(SidTune tune, int song = 0)
    {
        ArgumentNullException.ThrowIfNull(tune);
        if (song == 0)
            song = tune.StartSong;
        if (song < 1 || song > tune.Songs)
            return Fail(NoSong);
        return Length(tune.CreateMd5(song), song);
    }

    /// <summary>Whole seconds by exact key. Upstream truncates a failed lookup to zero.</summary>
    public int Length(string? md5, int song) => LengthMs(md5, song) / 1000;

    /// <summary>
    /// Milliseconds for a one-based subtune number, or -1 on failure. As in the
    /// native key-based API, song zero returns zero if the key exists.
    /// </summary>
    public int LengthMs(string? md5, int song)
    {
        if (parser == null)
            return Fail(NotLoaded);
        if (song < 0)
            return Fail(NoSong);
        if (md5 == null || parser.GetValue("Database", md5) is not { } entry)
            return Fail(Corrupt);

        ReadOnlySpan<char> remaining = entry;
        int end = remaining.IndexOf('\0');
        if (end >= 0)
            remaining = remaining[..end];
        int time = 0;
        for (int i = 0; i < song; ++i)
        {
            if (!TryParseTime(ref remaining, out time))
                return Fail(Corrupt);
        }
        return time;
    }

    private int Fail(string message)
    {
        Error = message;
        return -1;
    }

    private static bool TryParseTime(ref ReadOnlySpan<char> text, out int result)
    {
        result = 0;
        int minutes = ReadNumber(ref text);
        if (text.IsEmpty || text[0] != ':')
            return false;
        text = text[1..];
        int seconds = ReadNumber(ref text);
        result = unchecked((minutes * 60 + seconds) * 1000);
        if (!text.IsEmpty && text[0] == '.')
        {
            text = text[1..];
            int before = text.Length;
            int fraction = ReadNumber(ref text);
            int digits = before - text.Length;
            if (digits is < 1 or > 3 || fraction < 0)
                return false;
            result = unchecked(result + fraction * (digits == 1 ? 100 : digits == 2 ? 10 : 1));
        }

        // HVSC suffixes such as "(+)" belong to the preceding duration.
        int next = 0;
        while (next < text.Length && !IsSpace(text[next]))
            ++next;
        text = text[next..];
        return true;
    }

    private static bool IsSpace(char ch) => ch is ' ' or '\t' or '\n' or '\r' or '\f' or '\v';

    // Decimal strtol semantics including signs, skipped whitespace and leaving
    // the cursor untouched if no digits were consumed. The UCRT long is 32-bit.
    private static int ReadNumber(ref ReadOnlySpan<char> text)
    {
        int index = 0;
        while (index < text.Length && IsSpace(text[index]))
            ++index;
        bool negative = index < text.Length && text[index] == '-';
        if (negative || (index < text.Length && text[index] == '+'))
            ++index;
        int start = index;
        long value = 0;
        while (index < text.Length && char.IsAsciiDigit(text[index]))
        {
            value = Math.Min(2147483648L, value * 10 + (text[index] - '0'));
            ++index;
        }
        if (index == start)
            return 0;
        text = text[index..];
        return negative ? (int)-value : (int)Math.Min(int.MaxValue, value);
    }
}
