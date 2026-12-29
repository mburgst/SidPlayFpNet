// SPDX-License-Identifier: GPL-3.0-or-later
// C# port, 2026-12-29, of USBSID-Pico-driver in libsidplayfp 3.3.0.
// src/builders/usbsid-builder/driver/src/USBSID{,_Manager}.{h,cpp}
// Copyright (C) 2024-2026 LouD. Distributed without warranty.

using System.Diagnostics;

namespace SidPlayFp;

internal sealed partial class UsbSidPort
{
    // One byte stays unused to distinguish a full ring from an empty one.
    // The writer normally keeps 64 bytes in reserve until a flush arrives.
    private const int RingSize = 8192;
    private const int Reserve = 64;
    private const int Payload = 60; // fifteen complete four-byte writes
    private readonly byte[] ring = new byte[RingSize];
    private readonly object gate = new();
    private readonly Thread worker;
    private int head, queued, staged, generation;
    private bool flushing, sending, stopping;
    private int failures;

    internal int FreeBytes
    {
        get { lock (gate) return RingSize - 1 - queued; }
    }

    internal void Enqueue(ReadOnlySpan<byte> items)
    {
        if ((items.Length & 3) != 0) throw new ArgumentException("Expected four-byte writes.", nameof(items));
        lock (gate)
        {
            if (items.Length >= RingSize - queued)
                throw new InvalidOperationException("The USBSID ring has insufficient free space.");
            int tail = (head + queued) % RingSize;
            int first = Math.Min(items.Length, RingSize - tail);
            items[..first].CopyTo(ring.AsSpan(tail));
            items[first..].CopyTo(ring);
            queued += items.Length;
            if (queued > Reserve) Monitor.PulseAll(gate);
        }
    }

    internal void Flush()
    {
        lock (gate)
        {
            if (queued == 0 && staged == 0) return;
            flushing = true;
            Monitor.PulseAll(gate);
        }
    }

    internal void ResetRing()
    {
        lock (gate)
        {
            // Invalidate a packet already built but still waiting for the
            // command channel. An active transfer finishes before the reset.
            Interlocked.Increment(ref generation);
            head = queued = staged = 0;
            flushing = false;
            Monitor.PulseAll(gate);
        }
    }

    internal bool WaitForIdle(long start, TimeSpan timeout)
    {
        lock (gate)
        {
            while (queued > 0 || staged > 0 || sending)
            {
                TimeSpan remaining = timeout - Stopwatch.GetElapsedTime(start);
                if (remaining <= TimeSpan.Zero) return false;
                Monitor.Wait(gate, (int)Math.Min(int.MaxValue, Math.Ceiling(remaining.TotalMilliseconds)));
            }
            return true;
        }
    }

    private void WritePackets()
    {
        Span<byte> packet = stackalloc byte[64];
        while (true)
        {
            int current;
            lock (gate)
            {
                while (!stopping && !flushing && queued <= Reserve) Monitor.Wait(gate);
                if (stopping) return;

                int take = Math.Min(Payload - staged, flushing ? queued : queued - Reserve);
                int first = Math.Min(take, RingSize - head);
                ring.AsSpan(head, first).CopyTo(packet[(1 + staged)..]);
                ring.AsSpan(0, take - first).CopyTo(packet[(1 + staged + first)..]);
                head = (head + take) % RingSize;
                queued -= take;
                staged += take;
                if (!flushing && staged < Payload) continue;

                packet[0] = (byte)(0x80 | staged);
                packet[(1 + staged)..].Clear();
                staged = 0;
                flushing &= queued != 0;
                sending = true;
                current = generation;
            }

            // A blocking OS transfer runs outside the producer lock. A
            // single worker per board keeps the transfer order deterministic.
            try
            {
                lock (io)
                {
                    if (current == Volatile.Read(ref generation))
                    {
                        connection.Write(Out, packet, timeoutMs);
                        failures = 0;
                    }
                }
            }
            catch (Exception error)
            {
                if (Disconnected(error) || ++failures >= 3 || error is not (IOException or TimeoutException))
                    lost = true;
            }
            finally
            {
                lock (gate)
                {
                    sending = false;
                    Monitor.PulseAll(gate);
                }
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (stopping) return;
            stopping = true;
            Interlocked.Increment(ref generation);
            Monitor.PulseAll(gate);
        }
        try
        {
            StreamStop();
            if (!worker.Join(50))
            {
                connection.AbortPipe(Out);
                worker.Join();
            }
        }
        finally
        {
            connection.Dispose();
        }
    }
}
