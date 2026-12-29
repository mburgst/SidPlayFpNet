// SPDX-License-Identifier: GPL-2.0-or-later
// Adapted from libsidplayfp 3.3.0 SidConfig, 2026-12-29.
// Copyright 2011-2026 Leandro Nini, 2007-2010 Antti Lankila and 2000-2001 Simon White.
using ReSidFp;
using SidPlayFp.C64;
using SidPlayFp.Opl;

namespace SidPlayFp;

public enum C64Model { Pal, Ntsc, OldNtsc, Drean, PalM }
public enum SidEngine { ReSidFp, SidLite, ExSid, UsbSid, None, Custom }

/// <summary>Player settings. Tune hints take precedence unless overridden.</summary>
public sealed record PlaybackOptions
{
    public const int MaxPowerOnDelay = 0x1fff;
    public const int RandomPowerOnDelay = MaxPowerOnDelay + 1;
    public const int DefaultSampleRate = 48000;
    /// <summary>SidConfig() defaults before choosing a builder. Use with a
    /// Builder or Engine override to produce SID audio. Set a seed on the player
    /// for repeatable comparisons with the native randomized startup delay.</summary>
    public static PlaybackOptions NativeDefaults { get; } = new()
    {
        Engine = SidEngine.None, PowerOnDelay = RandomPowerOnDelay
    };
    public int SampleRate { get; init; } = DefaultSampleRate;
    /// <summary>A supplied builder takes precedence over Engine. Its lifetime belongs to the caller.</summary>
    public SidBuilder? Builder { get; init; }
    public SidEngine Engine { get; init; } = SidEngine.ReSidFp;
    public SidEngine EffectiveEngine => Builder?.Engine ?? Engine;
    /// <summary>Fallback I/O addresses for SID chips absent from the file. Zero disables each fallback.</summary>
    public ushort SecondSidAddress { get; init; }
    public ushort ThirdSidAddress { get; init; }
    /// <summary>Sampling method for reSIDfp. SIDLite uses its own sample clock.</summary>
    public SamplingMethod Sampling { get; init; } = SamplingMethod.Resample;
    public bool Stereo { get; init; }
    public C64Model DefaultC64Model { get; init; } = C64Model.Pal;
    public bool ForceC64Model { get; init; }
    public SidModel DefaultSidModel { get; init; } = SidModel.Mos8580;
    public bool ForceSidModel { get; init; }
    public CiaModel CiaModel { get; init; } = CiaModel.Mos8521;
    /// <summary>Enable the 8580 external input bias in reSIDfp.</summary>
    public bool DigiBoost { get; init; }
    /// <summary>Install the FM expansion even if the file does not request it.</summary>
    public bool ForceOpl { get; init; }
    public OplModel OplModel { get; init; } = OplModel.Ym3812;
    public bool ZeroXY { get; init; }

    /// <summary>0–8191 for a fixed delay. Higher 16-bit values request the native random delay.</summary>
    public int PowerOnDelay { get; init; }
    public ReadOnlyMemory<byte> KernalRom { get; init; }
    public ReadOnlyMemory<byte> BasicRom { get; init; }
    public ReadOnlyMemory<byte> CharacterRom { get; init; }

    /// <summary>Optional synchronous observer of CPU writes. Time is the absolute Phi1 clock,
    /// including warm-up. Do not reenter the player from this callback.</summary>
    public Action<long, int, byte, byte>? SidWrite { get; init; }
    /// <summary>Optional synchronous observer of FM writes (Phi1 clock, selected register, data).</summary>
    public Action<long, byte, byte>? OplWrite { get; init; }

    /// <summary>True when the native SidConfig settings differ. Mixer, ROMs,
    /// observers and the zero-X/Y patch are independent player operations.</summary>
    public bool Compare(PlaybackOptions other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return DefaultC64Model != other.DefaultC64Model || ForceC64Model != other.ForceC64Model ||
            DefaultSidModel != other.DefaultSidModel || ForceSidModel != other.ForceSidModel ||
            DigiBoost != other.DigiBoost || CiaModel != other.CiaModel || SampleRate != other.SampleRate ||
            SecondSidAddress != other.SecondSidAddress || ThirdSidAddress != other.ThirdSidAddress ||
            Builder != other.Builder || EffectiveEngine != other.EffectiveEngine ||
            PowerOnDelay != other.PowerOnDelay || Sampling != other.Sampling ||
            OplModel != other.OplModel || ForceOpl != other.ForceOpl;
    }

    internal void Validate()
    {
        if (SampleRate is < 8000 or > 192000) throw new ArgumentOutOfRangeException(nameof(SampleRate));
        if (!Enum.IsDefined(Engine)) throw new ArgumentOutOfRangeException(nameof(Engine));
        if (Builder is null && Engine is SidEngine.ExSid or SidEngine.UsbSid or SidEngine.Custom)
            throw new ArgumentException("This SID engine requires a builder.", nameof(Builder));
        if (EffectiveEngine == SidEngine.SidLite && SampleRate > 48000)
            throw new ArgumentOutOfRangeException(nameof(SampleRate), "SIDLite supports 8000 to 48000 Hz.");
        if (OplModel is not (OplModel.Ym3526 or OplModel.Ym3812))
            throw new ArgumentOutOfRangeException(nameof(OplModel), "C64 playback supports YM3526 and YM3812.");
        if (Sampling is not (SamplingMethod.Decimate or SamplingMethod.Resample))
            throw new ArgumentOutOfRangeException(nameof(Sampling));
        if (PowerOnDelay is < 0 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(PowerOnDelay));
        if (!Enum.IsDefined(DefaultC64Model)) throw new ArgumentOutOfRangeException(nameof(DefaultC64Model));
        if (!Enum.IsDefined(CiaModel)) throw new ArgumentOutOfRangeException(nameof(CiaModel));
        if (DefaultSidModel is not (SidModel.Mos6581 or SidModel.Mos8580))
            throw new ArgumentOutOfRangeException(nameof(DefaultSidModel));
        CheckRom(KernalRom, 8192, nameof(KernalRom));
        CheckRom(BasicRom, 8192, nameof(BasicRom));
        CheckRom(CharacterRom, 4096, nameof(CharacterRom));

        static void CheckRom(ReadOnlyMemory<byte> rom, int length, string name)
        {
            if (!rom.IsEmpty && rom.Length != length)
                throw new ArgumentException($"Expected {length} ROM bytes.", name);
        }
    }
}
