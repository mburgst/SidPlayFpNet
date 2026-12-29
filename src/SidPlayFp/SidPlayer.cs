// SPDX-License-Identifier: GPL-2.0-or-later
// Adapted from libsidplayfp 3.3.0 player.cpp and sidplayfp/sidplayfp.cpp, 2026-12-29.
// Copyright 2011-2025 Leandro Nini, 2007-2010 Antti Lankila and 2000-2001 Simon White.
using SidPlayFp.C64;
using SidPlayFp.Opl;

namespace SidPlayFp;

/// <summary>A single-threaded C64 player. Dispose the player before disposing an
/// external builder. Audio is signed 16-bit mono or interleaved stereo.</summary>
public sealed class SidPlayer : IDisposable
{
    public const int MaxEvents = 20000;
    private const string NoTune = "SIDPLAYER ERROR: No tune loaded";
    private readonly C64Machine machine = new();
    private SimpleMixer? mixer;
    private SidTune? tune;
    private int pending;
    private bool buffersExposed;
    private bool disposed;

    public PlaybackOptions Options { get; private set; } = new();
    public SidInfo Info { get; private set; } = new();
    public string Error { get; private set; } = "NA";
    public bool IsLoaded => tune != null;
    public SidTune Tune => tune ?? throw new InvalidOperationException(NoTune);
    public int Song { get; private set; }
    public int Channels => Options.Stereo ? 2 : 1;
    public int SampleRate => Options.SampleRate;
    public SidEngine Engine => Options.EffectiveEngine;
    public SidBuilder? Builder => machine.Builder;
    public OplModel? OplModel => machine.Opl?.Model;
    public int? GetSidLiteLevel(int index) => machine.Chips[index].LiteLevel;
    public C64Model Model => machine.Model;
    public double CpuFrequency => machine.Frequency;
    public long Clock => machine.Time;
    /// <summary>Elapsed time from CPU release, rounded at both clock endpoints.</summary>
    public uint TimeMs => machine.TimeMs;
    public uint Time => TimeMs / 1000;
    public ushort DriverAddress => Info.DriverAddress;
    public ushort Cia1TimerA => machine.TimerA;
    public int ChipCount => machine.Chips.Length;
    public SidModel GetSidModel(int index) => machine.Chips[index].Model;
    public ushort GetSidAddress(int index) => machine.Chips[index].Address;

    /// <summary>Last CPU writes before mute and filter overrides, without side effects.</summary>
    public ReadOnlySpan<byte> GetSidStatus(int index) => machine.Chips[index].Registers;

    public bool TryGetSidStatus(int index, Span<byte> registers)
    {
        if ((uint)index >= ChipCount || registers.Length < 32) return false;
        GetSidStatus(index).CopyTo(registers);
        return true;
    }

    /// <summary>One chip's output for the latest block. Consume before the next Play or Read call.</summary>
    public ReadOnlySpan<short> GetChipSamples(int index) => machine.Chips[index].Samples;

    /// <summary>Writable SID output from the latest Play block, equivalent to buffers().
    /// Call Mix after editing. The span expires on the next player operation.</summary>
    public Span<short> GetChipBuffer(int index)
    {
        CheckBufferAccess();
        return machine.Chips[index].Buffer;
    }

    public bool InstalledOpl => machine.Opl != null;

    /// <summary>Raw FM output from the latest Play block. The independent FM clock
    /// can produce a different number of samples from the SID clock. With no SID
    /// installed, Play returns zero and the generated FM samples are available here.</summary>
    public Span<short> OplBuffer
    {
        get
        {
            CheckBufferAccess();
            return machine.Opl is { } opl ? opl.Buffer : [];
        }
    }

    private void CheckBufferAccess()
    {
        ThrowIfDisposed();
        if (pending != 0) throw new InvalidOperationException("Read has buffered samples. Continue with Read.");
        buffersExposed = true;
    }

    /// <summary>Mono FM samples consumed by the latest mixer block, or empty without FM.</summary>
    public ReadOnlySpan<short> OplSamples =>
        machine.Opl is { } opl ? opl.ForMix(MixFrames) : [];

    private int MixFrames => ChipCount != 0 ? machine.Chips[^1].Count :
        machine.Opl is { } opl ? opl.Buffer.Length : 0;

    public ReadOnlySpan<short> MixedSamples => mixer is null ? [] : mixer.Samples;

    public SidPlayer() { }

    /// <summary>Use the header start song for zero or an out-of-range song number.</summary>
    public SidPlayer(SidTune tune, int song = 0, PlaybackOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tune);
        options ??= new();
        options.Validate();
        Start(tune, song, options);
    }

    private void Start(SidTune next, int song, PlaybackOptions options)
    {
        int selected = song < 1 || song > next.Songs ? next.StartSong : song;
        tune = null;
        buffersExposed = false;
        pending = Song = 0;
        mixer = null;
        machine.Load(next, selected, options);
        tune = next;
        Song = selected;
        Options = options;
        Info = new SidInfo(machine, next, selected, options);
        InitMixer(options.Stereo);
    }

    /// <summary>Release and recreate devices for a new tune or subtune. A null
    /// tune stops execution and retains the devices until the next load or Dispose.</summary>
    public bool Load(SidTune? next, int song = 0)
    {
        ThrowIfDisposed();
        if (next is null)
        {
            tune = null;
            pending = Song = 0;
            mixer?.Clear();
            return true;
        }
        try { Start(next, song, Options); return true; }
        catch (Exception ex) when (IsPlaybackError(ex)) { Error = ex.Message; return false; }
    }

    /// <summary>Stop playback and release the builder's devices immediately.</summary>
    public void Unload()
    {
        ThrowIfDisposed();
        Load(null);
        mixer = null;
        Info = new SidInfo();
        Info.UpdateRoms(Options);
        machine.Release();
    }

    /// <summary>Change playback settings. Identical configurations keep the running machine.</summary>
    public bool Configure(PlaybackOptions options)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(options);
        if (options == Options) return true;
        try
        {
            options.Validate();
            if (tune != null && (options.Compare(Options) || options.SidWrite != Options.SidWrite ||
                options.OplWrite != Options.OplWrite))
            {
                Start(tune, Song, options);
                return true;
            }
            if (options.Stereo != Options.Stereo) InitMixer(options.Stereo);
            if (!options.KernalRom.Equals(Options.KernalRom)) machine.SetKernal(options.KernalRom.Span);
            if (!options.BasicRom.Equals(Options.BasicRom)) machine.SetBasic(options.BasicRom.Span);
            if (!options.CharacterRom.Equals(Options.CharacterRom)) machine.SetChargen(options.CharacterRom.Span);
            Options = options;
            Info.UpdateRoms(options);
            return true;
        }
        catch (Exception ex) when (IsPlaybackError(ex))
        {
            Error = options.SampleRate is < 8000 or > 192000
                ? "SIDPLAYER ERROR: Unsupported sampling frequency." : ex.Message;
            return false;
        }
    }

    private static bool IsPlaybackError(Exception ex) =>
        ex is InvalidDataException or ArgumentException or InvalidOperationException or IOException
            or TimeoutException or PlatformNotSupportedException;

    /// <summary>Reboot the current tune without replacing SID devices or their mute masks.</summary>
    public bool Reset()
    {
        ThrowIfDisposed();
        if (tune == null) { Error = NoTune; return false; }
        pending = 0;
        mixer?.Clear();
        try
        {
            machine.Reset(tune, Song, Options);
            Info = new SidInfo(machine, tune, Song, Options);
            return true;
        }
        catch (Exception ex) when (IsPlaybackError(ex)) { Error = ex.Message; return false; }
    }

    /// <summary>Seed the optional random startup delay in the same units as time(nullptr).</summary>
    public void SetPowerOnSeed(uint seed) { ThrowIfDisposed(); machine.SetPowerOnSeed(seed); }

    /// <summary>Change the X/Y initialization patch for the next load or reset.</summary>
    public void ZeroXyHack(bool enable)
    {
        ThrowIfDisposed();
        Options = Options with { ZeroXY = enable };
    }

    /// <summary>Send the MOS6510 instruction trace to a writer, defaulting to standard output.</summary>
    public void Debug(bool enable, TextWriter? output = null)
    {
        ThrowIfDisposed();
        machine.Debug(enable ? output ?? Console.Out : null);
    }

    /// <summary>Voices 0 to 2 are oscillators, 3 masks volume-based samples.
    /// Changes affect future register writes. Invalid indices are ignored.</summary>
    public void Mute(int sid, int voice, bool enable)
    {
        ThrowIfDisposed();
        if ((uint)sid < ChipCount && (uint)voice < 4) machine.Chips[sid].Mute(voice, enable);
    }

    public void Filter(int sid, bool enable)
    {
        ThrowIfDisposed();
        if ((uint)sid < ChipCount) machine.Chips[sid].Filter(enable);
    }

    public void SetRoms(ReadOnlySpan<byte> kernal, ReadOnlySpan<byte> basic = default, ReadOnlySpan<byte> character = default)
    {
        ThrowIfDisposed();
        var options = Options with { KernalRom = kernal.ToArray(), BasicRom = basic.ToArray(), CharacterRom = character.ToArray() };
        options.Validate();
        machine.SetKernal(kernal);
        machine.SetBasic(basic);
        machine.SetChargen(character);
        Options = options;
        Info.UpdateRoms(Options);
    }

    public void SetKernal(ReadOnlySpan<byte> rom) => SetRom(Options with { KernalRom = rom.ToArray() });
    public void SetBasic(ReadOnlySpan<byte> rom) => SetRom(Options with { BasicRom = rom.ToArray() });
    public void SetChargen(ReadOnlySpan<byte> rom) => SetRom(Options with { CharacterRom = rom.ToArray() });

    private void SetRom(PlaybackOptions options)
    {
        options.Validate();
        if (!Configure(options)) throw new InvalidOperationException(Error);
    }

    /// <summary>Rebuild the mixer without restarting the C64. Can remix the most recent block.</summary>
    public void InitMixer(bool stereo)
    {
        ThrowIfDisposed();
        if (pending != 0) throw new InvalidOperationException("Read has buffered samples. Continue with Read.");
        if (stereo != Options.Stereo) Options = Options with { Stereo = stereo };
        if (tune == null) return;
        mixer = new SimpleMixer(tune, ChipCount, stereo, machine.Opl != null);
        mixer.Mix(machine.Chips, MixFrames, OplSamples);
    }

    /// <summary>Maximum number of interleaved samples for a play budget, as in getBufSize.</summary>
    public int GetBufferSize(int events = MaxEvents)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(events);
        return mixer == null ? 0 : (int)Math.Ceiling(SampleRate / CpuFrequency * Math.Min(events, MaxEvents)) * Channels;
    }

    /// <summary>Mix a prefix of the latest block, including edits made via the writable
    /// buffers. Returns individual interleaved samples without advancing playback.</summary>
    public int Mix(Span<short> destination, int frames)
    {
        ThrowIfDisposed();
        if ((uint)frames > MixedSamples.Length / Channels) throw new ArgumentOutOfRangeException(nameof(frames));
        if (buffersExposed && tune != null && frames > 0)
            mixer!.Mix(machine.Chips, MixFrames, OplSamples);
        int length = frames * Channels;
        MixedSamples[..length].CopyTo(destination);
        return length;
    }

    /// <summary>Advance by up to 20000 scheduler events. Returns frames per channel.</summary>
    public int Play(int events = MaxEvents)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(events);
        if (pending != 0) throw new InvalidOperationException("Read has buffered samples. Continue with Read.");
        if (tune == null) throw new InvalidOperationException(Error = NoTune);
        try
        {
            int frames = machine.Play(Math.Min(events, MaxEvents));
            buffersExposed = false;
            mixer!.Mix(machine.Chips, MixFrames, OplSamples);
            return frames;
        }
        catch (CpuHaltException ex) { Error = ex.Message; throw; }
    }

    /// <summary>Return false with frames = −1 and Error on the two native play failures.</summary>
    public bool TryPlay(int events, out int frames)
    {
        ThrowIfDisposed();
        if (tune == null) { Error = NoTune; frames = -1; return false; }
        try { frames = Play(events); return true; }
        catch (CpuHaltException) { frames = -1; return false; }
    }

    /// <summary>Fill whole frames and retain the unused tail of the last software block.</summary>
    public void Read(Span<short> destination)
    {
        ThrowIfDisposed();
        if (destination.Length % Channels != 0)
            throw new ArgumentException("Expected whole audio frames.", nameof(destination));
        if (Engine is not (SidEngine.ReSidFp or SidEngine.SidLite or SidEngine.Custom))
            throw new InvalidOperationException("Use Play to advance external or silent devices.");
        while (!destination.IsEmpty)
        {
            if (pending == 0) pending = Play() * Channels;
            if (pending == 0) throw new InvalidOperationException("The selected SID backend did not produce PCM.");
            int amount = Math.Min(destination.Length, pending);
            MixedSamples[^pending..][..amount].CopyTo(destination);
            destination = destination[amount..];
            pending -= amount;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    public void Dispose()
    {
        if (disposed) return;
        machine.Debug(null);
        tune = null;
        mixer = null;
        disposed = true;
        machine.Release();
    }
}
