// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of the PSID/RSID loader in libsidplayfp v3.3.0.
// src/sidtune/{PSID,SidTuneBase}.cpp and src/sidplayfp/SidTuneInfo.h
// Copyright 2012-2015 Leandro Nini <drfiemost@users.sourceforge.net> (PSID)
// Copyright 2011-2021 Leandro Nini <drfiemost@users.sourceforge.net> (SidTuneBase)
// Copyright 2011-2017 Leandro Nini (SidTuneInfo)
// Copyright 2026 LouD
// Copyright 2007-2010 Antti Lankila
// Copyright 2000-2001 Simon White
// Distributed without warranty. See the accompanying GNU General Public License.

using System.Buffers.Binary;

namespace SidPlayFp;

public enum SidFileType { Psid, Rsid, Mus, MusStr, Prg, P00 }
public enum SidClock { Unknown, Pal, Ntsc, Any }
public enum SidModel { Unknown, Mos6581, Mos8580, Any }
public enum SidCompatibility { C64, Psid, R64, Basic }
public enum SidPan { Center, Left, Right }
public enum SidPanLayout { Standard, Lcr, CenterFirst, Centered }
public enum SidPanMode { Direct, Reverse, Group, Spread }
public enum SidSpeed { Vbi = 0, Cia1A = 60 }

public readonly record struct SidChip(ushort Address, SidModel Model, SidPan Pan);

/// <summary>
/// A parsed C64 tune or program. Song numbers begin at one and chip indices at zero.
/// SID header strings preserve Latin-1 bytes. MUS and P00 text uses the native
/// PETSCII conversion. Escape control characters when displaying untrusted files.
/// </summary>
public sealed partial class SidTune
{
    public const int Md5Length = 32;
    private const int MaxSongs = 256;
    private const int MaxMemory = 65_536;
    private const int MaxFileLength = MaxMemory + 2 + 124;
    internal const string OpenFailed = "SIDTUNE ERROR: Could not open file for binary input";
    private const string Empty = "SIDTUNE ERROR: No data to load";
    private const string UnknownFormat = "SIDTUNE ERROR: Could not determine file format";
    private const string Truncated = "SIDTUNE ERROR: File is most likely truncated";
    private const string TooLong = "SIDTUNE ERROR: Input data too long";
    private const string DataTooLong = "SIDTUNE ERROR: Size of music data exceeds C64 memory";
    private const string BadAddress = "SIDTUNE ERROR: Bad address data";
    private readonly uint speed;
    private readonly int[] lengths = [];
    private readonly ReadOnlyMemory<byte> originalFile;

    public SidFileType FileType { get; }
    public int Version { get; }
    public bool IsRsid { get; }
    public string Format { get; }
    public string Title { get; } = string.Empty;
    public string Author { get; } = string.Empty;
    public string Released { get; } = string.Empty;
    public IReadOnlyList<string> InfoStrings { get; } = [];
    public IReadOnlyList<string> Comments { get; } = [];
    public int Songs { get; }
    public int StartSong { get; }
    internal SidClock InitialClock { get; }
    public SidClock Clock { get; }
    public SidCompatibility Compatibility { get; }
    public ushort LoadAddress { get; }
    public ushort InitAddress { get; }
    public ushort PlayAddress { get; }
    public byte RelocStartPage { get; }
    public byte RelocPages { get; }
    public bool FixLoad { get; }
    public bool FmOpl { get; }
    public bool HasPanning => Version == 5;
    public SidPanLayout PanLayout { get; }
    public SidPanMode PanMode { get; }
    public IReadOnlyList<SidChip> Chips { get; }
    public int FileLength { get; }

    // The native indexed accessors have defined defaults for absent entries.
    public SidChip GetChip(int index) => (uint)index < (uint)Chips.Count ? Chips[index] : default;
    public string GetInfoString(int index) => (uint)index < (uint)InfoStrings.Count ? InfoStrings[index] : "";
    public string GetCommentString(int index) => (uint)index < (uint)Comments.Count ? Comments[index] : "";

    /// <summary>File offset of the first program byte, after any embedded load address.</summary>
    public int DataOffset { get; }

    /// <summary>Owned payload without headers or song lengths. MUS images retain
    /// the two-byte prefixes consumed by the guest players.</summary>
    public ReadOnlyMemory<byte> C64Data { get; }

    /// <summary>Reads PSID, RSID, MUS or combined MUS/STR from memory.
    /// Supply a filename to detect PRG, C64 and PC64 containers.</summary>
    /// <exception cref="InvalidDataException">Malformed or unsupported SID data.</exception>
    public static SidTune Parse(ReadOnlySpan<byte> file)
    {
        if (file.IsEmpty) throw new InvalidDataException(Empty);
        if (file.Length > MaxFileLength && (file.Length > MaxFileLength + MaxSongs * 4 ||
            !HasSidHeader(file) || BinaryPrimitives.ReadUInt16BigEndian(file[4..]) != 5))
            throw new InvalidDataException(TooLong);
        if (HasSidHeader(file)) return new SidTune(file);
        if (IsMus(file)) return ParseMus(file);
        throw new InvalidDataException(UnknownFormat);
    }

    private SidTune(ReadOnlySpan<byte> file)
    {
        FileLength = file.Length;
        if (file.Length < 120)
            throw new InvalidDataException(Truncated);

        IsRsid = file[..4].SequenceEqual("RSID"u8);
        FileType = IsRsid ? SidFileType.Rsid : SidFileType.Psid;
        Format = IsRsid ? "Real C64 one-file format (RSID)" : "PlaySID one-file format (PSID)";
        if (!IsRsid && !file[..4].SequenceEqual("PSID"u8))
            throw new InvalidDataException("Expected a PSID or RSID file.");

        Version = BinaryPrimitives.ReadUInt16BigEndian(file[4..]);
        if (Version >= 2 && file.Length < 126)
            throw new InvalidDataException(Truncated);
        if (Version is < 1 or > 5 || (IsRsid && Version == 1))
            throw new InvalidDataException(IsRsid ? "Unsupported RSID version" : "Unsupported PSID version");

        int headerSize = Version == 1 ? 118 : 124;
        int offset = BinaryPrimitives.ReadUInt16BigEndian(file[6..]);
        if (offset < headerSize)
            throw new InvalidDataException("SID data offset lies inside the header.");

        ushort load = BinaryPrimitives.ReadUInt16BigEndian(file[8..]);
        ushort init = BinaryPrimitives.ReadUInt16BigEndian(file[10..]);
        ushort play = BinaryPrimitives.ReadUInt16BigEndian(file[12..]);
        int declaredSongs = BinaryPrimitives.ReadUInt16BigEndian(file[14..]);
        int start = BinaryPrimitives.ReadUInt16BigEndian(file[16..]);
        uint rawSpeed = BinaryPrimitives.ReadUInt32BigEndian(file[18..]);
        int flags = Version >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(file[118..]) : 0;
        Compatibility = IsRsid
            ? ((flags & 2) != 0 ? SidCompatibility.Basic : SidCompatibility.R64)
            : (Version == 1 || (flags & 2) != 0 ? SidCompatibility.Psid : SidCompatibility.C64);
        Songs = Math.Clamp(declaredSongs, 1, MaxSongs);
        StartSong = start < 1 || start > Songs ? 1 : start;
        // Upstream fills both per-song tables before repairing a zero song count.
        speed = declaredSongs == 0 ? 0u : IsRsid ? uint.MaxValue : rawSpeed;
        InitialClock = (SidClock)((flags >> 2) & 3);
        Clock = declaredSongs == 0 ? SidClock.Unknown : InitialClock;
        (Title, Author, Released) = Psid.ReadMetadata(file.Slice(22, 96), Version);
        InfoStrings = Array.AsReadOnly<string>([Title, Author, Released]);

        if (Version == 5)
        {
            PanLayout = (SidPanLayout)((flags >> 6) & 3);
            PanMode = (SidPanMode)((flags >> 8) & 3);
            FmOpl = (flags & 0x0800) != 0;
        }
        Chips = Array.AsReadOnly(Psid.ReadChips(file, Version, flags, PanLayout, PanMode, FmOpl));

        // All declared entries occupy space, even if only 256 are exposed.
        int trailerSize = Version == 5 && (flags & 0x0400) != 0 ? Math.Max(1, declaredSongs) * 4 : 0;
        if (trailerSize != 0 && trailerSize > file.Length - offset)
            throw new InvalidDataException("Song length table does not fit in the file");
        if (IsRsid && (load != 0 || play != 0 || rawSpeed != 0))
            throw new InvalidDataException("SIDTUNE ERROR: File contains invalid data");
        if ((flags & 1) != 0)
            throw new InvalidDataException("Compute!'s Sidplayer MUS data is not supported yet");
        if (offset > file.Length)
            throw new InvalidDataException(Truncated);
        int dataEnd = file.Length - trailerSize;
        lengths = trailerSize == 0 ? [] : Psid.ReadLengths(file[dataEnd..], Songs);

        if (load == 0)
        {
            if (dataEnd - offset < 2)
                throw new InvalidDataException("SIDTUNE ERROR: File is incomplete or corrupt");
            load = BinaryPrimitives.ReadUInt16LittleEndian(file[offset..]);
            offset += 2;
        }
        ReadOnlySpan<byte> data = file[offset..dataEnd];
        LoadAddress = load;
        InitAddress = init == 0 && Compatibility != SidCompatibility.Basic ? load : init;
        PlayAddress = play == 0xffff ? (ushort)0 : play;
        if (Compatibility == SidCompatibility.Basic && InitAddress != 0)
            throw new InvalidDataException(BadAddress);
        if (Version >= 2)
            (RelocStartPage, RelocPages) = CheckRelocation(file[120], file[121], load, data.Length);
        CheckCompatibility(data.Length);
        if (data.Length is 0 or > MaxMemory)
            throw new InvalidDataException(data.IsEmpty ? Empty : DataTooLong);

        // Check the payload size itself. A trailer byte is never part of the address.
        FixLoad = data.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(data) == load + 2;
        DataOffset = offset;
        originalFile = file.ToArray();
        C64Data = originalFile.Slice(offset, data.Length);
    }

    /// <summary>Gets the timing source for a song, falling back to StartSong for invalid numbers.</summary>
    public SidSpeed GetSongSpeed(int song)
    {
        if (Compatibility == SidCompatibility.R64)
            return SidSpeed.Cia1A;
        if (song < 1 || song > Songs)
            song = StartSong;
        // PlaySID wraps the bit index. PSIDv2NG reuses the last bit after song 32.
        int bit = Compatibility == SidCompatibility.Psid ? (song - 1) & 31 : Math.Min(song - 1, 31);
        return (speed & (1u << bit)) != 0 ? SidSpeed.Cia1A : SidSpeed.Vbi;
    }

    /// <summary>Gets an embedded duration in milliseconds, or zero when absent or invalid.</summary>
    public int GetSongLength(int song) => song >= 1 && song <= lengths.Length ? lengths[song - 1] : 0;

    private void CheckCompatibility(int size)
    {
        if (Compatibility != SidCompatibility.R64)
            return;

        if (LoadAddress < 0x07e8 || InitAddress < LoadAddress || InitAddress >= LoadAddress + size ||
            InitAddress is >= 0xa000 and < 0xc000 or >= 0xd000)
            throw new InvalidDataException(BadAddress);
    }

    private static (byte Start, byte Pages) CheckRelocation(byte start, byte pages, ushort load, int size)
    {
        if (start == 0xff)
            return (0xff, 0);
        if (pages == 0)
            return (0, 0);

        // Keep the page-based endpoint comparisons of SidTuneBase::checkRelocInfo.
        int end = start + pages - 1;
        int loadFirst = load >> 8;
        int loadLast = (loadFirst + ((size - 1) >> 8)) & 0xff;
        if (start < 4 || IsReserved(start) || IsReserved(end) ||
            (start <= loadFirst && end >= loadFirst) || (start <= loadLast && end >= loadLast))
            throw new InvalidDataException("SIDTUNE ERROR: Bad reloc data");

        return (start, pages);

        static bool IsReserved(int page) => page is >= 0xa0 and <= 0xbf or >= 0xd0;
    }
}
