// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 src/sidplayfp/sidbuilder.{h,cpp}, 2026-12-29.
// Copyright 2011-2025 Leandro Nini, 2007-2010 Antti Lankila and 2000-2001 Simon White.
using SidPlayFp.C64;

namespace SidPlayFp;

/// <summary>
/// Creates one device per SID and tracks it until its player releases it.
/// Keep the builder alive for the lifetime of its players. Make changes between
/// playback calls on the same thread. A setting applies to every attached device.
/// </summary>
public abstract class SidBuilder : IDisposable
{
    private readonly List<SidDevice> devices = [];
    private bool disposed;

    protected SidBuilder(string name) => Name = name ?? throw new ArgumentNullException(nameof(name));

    public string Name { get; }
    public string Error { get; protected set; } = "N/A";
    public abstract string Credits { get; }
    public virtual SidEngine Engine => SidEngine.Custom;
    public int UsedDevices => devices.Count;
    protected IReadOnlyList<SidDevice> Devices => devices;

    protected void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    protected abstract SidDevice Create(int index, SidChip chip, SidModel model,
        double cpuFrequency, PlaybackOptions options, EventScheduler scheduler);

    /// <summary>Acquire one standalone device on its own clock. For a shared C64
    /// timeline supply this builder to SidPlayer instead. Dispose the returned
    /// handle to unlock this device.</summary>
    public SidDeviceHandle Lock(SidModel model, double cpuFrequency = 4433618.75 * 4 / 18,
        PlaybackOptions? options = null)
    {
        ThrowIfDisposed();
        if (!double.IsFinite(cpuFrequency) || cpuFrequency <= 0 || cpuFrequency > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(cpuFrequency));
        var settings = (options ?? new PlaybackOptions()) with { Builder = this };
        settings.Validate();
        var scheduler = new EventScheduler();
        var device = Lock(0, new SidChip(0xd400, model, SidPan.Center), model, cpuFrequency, settings, scheduler);
        try
        {
            device.Reset();
            return new SidDeviceHandle(this, device, scheduler);
        }
        catch
        {
            Unlock(device);
            throw;
        }
    }

    /// <summary>Release a standalone device. Foreign or already released handles are ignored.</summary>
    public void Unlock(SidDeviceHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.Builder == this) Unlock(handle.Device);
    }

    internal SidDevice Lock(int index, SidChip chip, SidModel model,
        double cpuFrequency, PlaybackOptions options, EventScheduler scheduler)
    {
        ThrowIfDisposed();
        if (model is not (SidModel.Mos6581 or SidModel.Mos8580))
            throw new ArgumentOutOfRangeException(nameof(model));
        try
        {
            // v3.3.0 always creates a fresh chip here. Its first machine reset
            // follows the scheduler reset, once all devices have been attached.
            SidDevice device = Create(index, chip, model, cpuFrequency, options, scheduler)
                ?? throw new InvalidOperationException($"{Name} ERROR: No available SIDs to lock");
            devices.Add(device);
            return device;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            throw;
        }
    }

    internal void Unlock(SidDevice device)
    {
        if (devices.Remove(device))
            device.Detach();
    }

    /// <summary>
    /// Release all devices and retain the settings. This invalidates any attached players.
    /// </summary>
    public void Remove() => UnlockAll(devices.ToArray());

    internal void UnlockAll(ReadOnlySpan<SidDevice> attached)
    {
        // A transport failure on one device must not leak the remaining slots.
        List<Exception>? failures = null;
        foreach (var device in attached)
        {
            try { Unlock(device); }
            catch (Exception ex) { (failures ??= []).Add(ex); }
        }
        if (failures is not null)
        {
            Error = $"{Name} could not release {failures.Count} SID device(s).";
            throw new InvalidOperationException(Error,
                failures.Count == 1 ? failures[0] : new AggregateException(failures));
        }
    }

    protected virtual void DisposeCore() { }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { Remove(); }
        finally { DisposeCore(); }
        GC.SuppressFinalize(this);
    }
}

/// <summary>One SID driven directly by register I/O and elapsed chip cycles.</summary>
public sealed class SidDeviceHandle : IDisposable
{
    private readonly EventScheduler scheduler;
    private readonly ScheduledEvent end = new(static () => { });
    internal SidDevice Device { get; }
    public SidBuilder Builder { get; }
    public SidModel Model => Device.Model;
    public long Clock => scheduler.GetTime(Phase.Phi1);
    public ReadOnlySpan<byte> Registers => Active.Registers;
    public ReadOnlySpan<short> Samples => Active.Samples;
    private SidDevice Active => Device.IsDetached ? throw new ObjectDisposedException(nameof(SidDeviceHandle)) : Device;

    internal SidDeviceHandle(SidBuilder builder, SidDevice device, EventScheduler scheduler) =>
        (Builder, Device, this.scheduler) = (builder, device, scheduler);

    public void Reset()
    {
        var device = Active;
        scheduler.Reset();
        device.Reset();
    }

    /// <summary>Run chip clocks. Samples remains valid until the next block or reset.</summary>
    public int Advance(int cycles)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cycles);
        var device = Active;
        device.BeginBlock();
        scheduler.Schedule(end, cycles, Phase.Phi1);
        while (scheduler.IsPending(end)) scheduler.Clock();
        device.Flush(Clock);
        return device.Count;
    }

    public void Write(byte register, byte data) => Active.Write(Clock, register, data);
    public byte Read(byte register) => Active.Read(Clock, register);
    public void Mute(int voice, bool enable) => Active.Mute(voice, enable);
    public void Filter(bool enable) => Active.Filter(enable);
    public void Dispose() => Builder.Unlock(this);
}
