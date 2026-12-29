// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 sidplayfp/SidInfo.h, SidInfo.cpp, SidInfoImpl.h
// and player.cpp, 2026-12-29.
// Copyright 2011-2025 Leandro Nini, 2007-2010 Antti Lankila and 2000-2001 Simon White.
using SidPlayFp.C64;

namespace SidPlayFp;

/// <summary>Player metadata. Name, version and credits describe the upstream engine.</summary>
public sealed partial class SidInfo
{
    private readonly SidModel[] models = [];

    public string Name => "libsidplayfp";
    public string Version => "3.3.0";
    public int NumberOfCredits => 4;
    public ushort DriverAddress { get; }
    public ushort DriverLength { get; }
    /// <summary>Effective startup delay including the engine's 8000-cycle base delay.</summary>
    public int PowerOnDelay { get; }
    public string SpeedString { get; } = string.Empty;
    public string KernalDescription { get; private set; } = string.Empty;
    public string BasicDescription { get; private set; } = string.Empty;
    public string ChargenDescription { get; private set; } = string.Empty;
    public int NumberOfSids => models.Length;

    internal SidInfo() { }

    internal SidInfo(C64Machine machine, SidTune tune, int song, PlaybackOptions options)
    {
        DriverAddress = machine.DriverAddress;
        DriverLength = machine.DriverLength;
        PowerOnDelay = machine.PowerOnDelay;
        SpeedString = DescribeSpeed(machine.Model, tune.Clock, tune.GetSongSpeed(song));
        models = new SidModel[machine.Chips.Length];
        for (int i = 0; i < models.Length; i++)
            models[i] = machine.Chips[i].Model;
        UpdateRoms(options);
    }

    /// <summary>Returns the installed model, or Unknown for an invalid zero-based index.</summary>
    public SidModel GetSidModel(int index) =>
        (uint)index < (uint)models.Length ? models[index] : SidModel.Unknown;

    /// <summary>Returns the indexed upstream credit, or an empty string outside the list.</summary>
    public string GetCredits(int index) => index switch
    {
        0 => "libsidplayfp V3.3.0 Engine:\n" +
            "\tCopyright (C) 2000 Simon White\n" +
            "\tCopyright (C) 2007-2010 Antti Lankila\n" +
            "\tCopyright (C) 2010-2026 Leandro Nini\n" +
            "\thttps://github.com/libsidplayfp/libsidplayfp/\n",
        1 => "MOS6510 Cycle Exact Emulation\n" +
            "\t(C) 2000 Simon A. White\n" +
            "\t(C) 2008-2010 Antti S. Lankila\n" +
            "\t(C) 2011-2026 Leandro Nini\n",
        2 => "MOS6526/8521 (CIA) Emulation:\n" +
            "\tCopyright (C) 2001-2004 Simon White\n" +
            "\tCopyright (C) 2007-2010 Antti S. Lankila\n" +
            "\tCopyright (C) 2009-2014 VICE Project\n" +
            "\tCopyright (C) 2011-2021 Leandro Nini\n",
        3 => "MOS6567/6569/6572/6573 (VIC II) Emulation:\n" +
            "\tCopyright (C) 2001 Simon White\n" +
            "\tCopyright (C) 2007-2010 Antti Lankila\n" +
            "\tCopyright (C) 2009-2014 VICE Project\n" +
            "\tCopyright (C) 2011-2021 Leandro Nini\n",
        _ => string.Empty
    };

    private static string DescribeSpeed(C64Model model, SidClock requested, SidSpeed speed)
    {
        // Player::c64model groups PAL-N with PAL and PAL-M with NTSC.
        if (model is C64Model.Pal or C64Model.Drean)
        {
            if (speed == SidSpeed.Cia1A) return "CIA (PAL)";
            return requested == SidClock.Ntsc ? "60 Hz VBI (PAL FIXED)" : "50 Hz VBI (PAL)";
        }
        if (speed == SidSpeed.Cia1A) return "CIA (NTSC)";
        return requested == SidClock.Pal ? "50 Hz VBI (NTSC FIXED)" : "60 Hz VBI (NTSC)";
    }
}
