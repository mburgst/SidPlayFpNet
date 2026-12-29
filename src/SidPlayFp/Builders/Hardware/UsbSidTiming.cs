// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libsidplayfp 3.3.0 src/builders/usbsid-builder/
// usbsid.h, usbsid-builder.cpp and usbsid-emu.{h,cpp}.
// Copyright 2024-2026 LouD.

using System.Diagnostics;

namespace SidPlayFp;

// A deterministic clock can replace wall time in trace tests.
internal interface IUsbSidTime
{
    long Nanoseconds { get; }
    void Wait(long nanoseconds);
}

internal sealed class UsbSidWallClock : IUsbSidTime
{
    private readonly long origin = Stopwatch.GetTimestamp();
    public long Nanoseconds => Stopwatch.GetElapsedTime(origin).Ticks * 100;

    public void Wait(long nanoseconds)
    {
        long deadline = Nanoseconds + nanoseconds;
        while (true)
        {
            long left = deadline - Nanoseconds;
            if (left <= 0) return;
            if (left > 1_000_000) Thread.Sleep(TimeSpan.FromTicks((left - 500_000) / 100));
            else Thread.Yield();
        }
    }
}

public sealed partial class UsbSidBuilder
{
    private const int RingLowWater = 1024;
    private const long RingTimeoutNs = 500_000_000;
    private const long ResyncLagNs = 250_000_000;
    private long[] lastWrite = [];
    private bool stalled;
    private long originNs, originCycle, lastPace;
    private double cycleNs = 1000;
    private int frameCycles = 19656;

    private void ResetBoards()
    {
        transport.ResetRingBuffers();
        transport.ResetRegisters();
        transport.Start();
        transport.Unmute();
        Array.Clear(lastWrite);
        stalled = false;
        lastPace = originCycle = 0;
        originNs = time.Nanoseconds;
    }

    private void SetClockRate(float systemClock)
    {
        if (systemClock <= 0) return;
        cycleNs = 1e9 / systemClock;
        frameCycles = systemClock < 1_000_000f ? 19656 : 17096;

        // The firmware takes a fixed set of rates. Ties use the first one.
        ReadOnlySpan<int> rates = [1_000_000, 985_248, 1_022_727, 1_023_440, 1_022_730];
        int hz = (int)Math.Round(systemClock, MidpointRounding.AwayFromZero);
        int best = rates[0];
        foreach (int candidate in rates[1..])
            if (Math.Abs(candidate - hz) < Math.Abs(best - hz)) best = candidate;
        transport.SetClockRate(best, suspendSids: true);
        originCycle = lastPace;
        originNs = time.Nanoseconds;
    }

    private void Pace(long now)
    {
        transport.Flush();
        lastPace = now;

        // Measure from a fixed anchor. Ordinary jitter must not accumulate.
        long due = originNs + (long)((now - originCycle) * cycleNs);
        long current = time.Nanoseconds;
        if (current < due) time.Wait(due - current);
        else if (current - due > ResyncLagNs)
        {
            originNs = current;
            originCycle = now;
        }
    }

    private void Write(Route route, byte offset, byte value, long now)
    {
        long delta = now - lastWrite[route.Board];
        lastWrite[route.Board] = now;
        if (delta > ushort.MaxValue) delta = Math.Min(now - lastPace, ushort.MaxValue);
        // The register access itself consumes one cycle.
        ushort cycles = delta > 1 ? (ushort)(delta - 1) : (ushort)0;

        if (transport.RingFreeBytes(route.Logical) < RingLowWater)
        {
            if (stalled) return;
            long deadline = time.Nanoseconds + RingTimeoutNs;
            while (transport.RingFreeBytes(route.Logical) < RingLowWater && time.Nanoseconds < deadline)
                time.Wait(200_000);
            if (transport.RingFreeBytes(route.Logical) < RingLowWater)
            {
                // A full ring cannot distinguish a wrap from an empty queue.
                // Drop writes until the board has room again.
                stalled = true;
                Trace.TraceWarning("USBSID: board stopped accepting writes, dropping writes");
                return;
            }
        }
        stalled = false;
        transport.Write(route.Logical, (byte)(route.RegisterBase + offset), value, cycles);
    }
}
