// SPDX-License-Identifier: GPL-2.0-or-later
// C# translation of libsidplayfp 3.3.0 src/sidplayfp/SidTune.cpp,
// SidTuneInfo.h and src/sidtune/SidTuneBase.cpp.
// Copyright 2011-2021 Leandro Nini, 2007-2010 Antti Lankila and 2000-2001 Simon White.
namespace SidPlayFp;

/// <summary>
/// Reusable, stateful front end to the immutable SidTune parser. Loading clears
/// the selection. Call SelectSong(0) for the default before looking up durations.
/// Use separate instances for independent simultaneous selections.
/// </summary>
public sealed class SidTuneLoader
{
    private const string Success = "No errors";
    private string[]? extensions;

    public SidTune? Tune { get; private set; }
    public bool Status { get; private set; } = true;
    public string StatusString { get; private set; } = Success;
    public int CurrentSong { get; private set; }
    public SidSpeed SongSpeed => CurrentSong == 0 ? SidSpeed.Vbi : Tune!.GetSongSpeed(CurrentSong);
    public SidClock ClockSpeed => CurrentSong == 0 ? Tune?.InitialClock ?? SidClock.Unknown : Tune!.Clock;
    public ReadOnlyMemory<byte> C64Data => Tune?.C64Data ?? default;

    /// <summary>Optional local MUS player images, attached on the next successful load or read.</summary>
    public MusPlayerImages? MusPlayers { get; set; }

    /// <summary>Override the companion search order for this loader. Null restores defaults.</summary>
    public void SetFileNameExtensions(IEnumerable<string>? fileNameExtensions) =>
        extensions = fileNameExtensions?.ToArray();

    /// <summary>Clear the tune with null, or load a file, optionally via a callback.</summary>
    public bool Load(string? path, Func<string, byte[]?>? loader = null, bool separatorIsSlash = false)
    {
        Reset();
        if (path == null) return true;
        if (path.Length == 0) return Fail(SidTune.OpenFailed);
        try
        {
            return Accept(SidTune.Load(path, loader, extensions, separatorIsSlash));
        }
        catch (InvalidDataException ex) { return Fail(ex.Message); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or
                                   UnauthorizedAccessException or PathTooLongException)
        {
            return Fail(SidTune.OpenFailed);
        }
        catch (IOException) { return Fail("SIDTUNE ERROR: Could not load input file"); }
    }

    /// <summary>Replace the current tune with a single-file SID or MUS memory image.</summary>
    public bool Read(ReadOnlySpan<byte> file)
    {
        Reset();
        try { return Accept(SidTune.Parse(file)); }
        catch (InvalidDataException ex) { return Fail(ex.Message); }
    }

    private void Reset()
    {
        Tune = null;
        CurrentSong = 0;
        StatusString = Success;
        Status = true;
    }

    private bool Accept(SidTune tune)
    {
        Tune = MusPlayers != null && tune.FileType is SidFileType.Mus or SidFileType.MusStr
            ? tune.WithMusPlayers(MusPlayers) : tune;
        return true;
    }

    private bool Fail(string error)
    {
        StatusString = error;
        return Status = false;
    }

    /// <summary>Zero or out of range selects the starting song. Returns zero when empty.</summary>
    public int SelectSong(int song) => CurrentSong = Tune == null ? 0
        : song < 1 || song > Tune.Songs ? Tune.StartSong : song;

    /// <summary>Get metadata for the loaded file, optionally selecting a song first.</summary>
    public SidTune? GetInfo(int? song = null)
    {
        if (song.HasValue) SelectSong(song.Value);
        return Tune;
    }

    /// <summary>The native legacy calculation restores the previous selection by calling
    /// selectSong, which activates the default if no song was selected.</summary>
    public string? CreateMd5()
    {
        string? key = Tune?.CreateMd5(CurrentSong);
        if (key != null && CurrentSong == 0) SelectSong(0);
        return key;
    }

    public string? CreateMd5New() => Tune?.CreateMd5New();

    /// <summary>False when empty. The same memory and guest checks as SidTune.PlaceInMemory apply.</summary>
    public bool PlaceInMemory(Span<byte> ram)
    {
        if (Tune == null) return false;
        Tune.PlaceInMemory(ram);
        return true;
    }
}
