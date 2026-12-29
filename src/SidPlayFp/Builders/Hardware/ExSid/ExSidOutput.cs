// SPDX-License-Identifier: GPL-2.0-only
// 2026-12-29: C# port of libexsid 2.1.0 exSID.c, xSoutb and _exSID_thread_output.
// Copyright 2015-2018, 2021 Thibaut VARENE.

using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace SidPlayFp;

/// <summary>One producer, optionally one blocking USB writer. At most one
/// transfer is in flight while the producer fills the next buffer.</summary>
internal sealed class ExSidOutput
{
    private readonly ExSidFtdi ftdi;
    private readonly bool needsWait;
    private readonly Thread? worker;
    private readonly object gate = new();
    private byte[] back;
    private int count, postDelay;
    private bool ready, writing, stop;
    private volatile ExceptionDispatchInfo? failure;
    private bool reported;

    internal ExSidOutput(ExSidFtdi ftdi, int size, bool needsWait, bool threaded)
    {
        this.ftdi = ftdi;
        this.needsWait = needsWait;
        back = new byte[size];
        if (!threaded) return;
        var front = new byte[size];
        worker = new Thread(() => WriteLoop(front)) { IsBackground = true, Name = "exSID output" };
        worker.Start();
    }

    internal void ThrowIfFailed()
    {
        if (failure is not { } error) return;
        reported = true;
        error.Throw();
    }

    internal void Put(byte value, int flush = 0)
    {
        back[count++] = value;
        if (count == back.Length || flush != 0) Submit(flush);
    }

    internal void DelayBytes(int remaining)
    {
        while (remaining > 0)
        {
            int amount = Math.Min(remaining, back.Length - count);
            back.AsSpan(count, amount).Fill(0x9d);
            count += amount;
            remaining -= amount;
            if (count == back.Length) Submit(0);
        }
    }

    private void Submit(int delay)
    {
        if (worker == null)
        {
            int length = count;
            count = 0;
            try { Write(back, length, delay); }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
                reported = true;
                throw;
            }
            return;
        }

        lock (gate)
        {
            ThrowIfFailed();
            postDelay = delay;
            ready = true;
            Monitor.PulseAll(gate);
            // Return once the writer has exchanged buffers. Only an explicit
            // Flush or shutdown also waits for completion of the USB transfer.
            while (ready && failure == null) Monitor.Wait(gate);
            ThrowIfFailed();
        }
    }

    private void WriteLoop(byte[] front)
    {
        try
        {
            while (true)
            {
                int length, delay;
                lock (gate)
                {
                    while (!ready && !stop) Monitor.Wait(gate);
                    if (stop) return;
                    (front, back) = (back, front);
                    length = count;
                    count = 0;
                    delay = postDelay;
                    ready = false;
                    writing = true;
                    Monitor.PulseAll(gate);
                }

                Write(front, length, delay);
                lock (gate)
                {
                    writing = false;
                    Monitor.PulseAll(gate);
                }
                if (delay < 0) return;
            }
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
                Monitor.PulseAll(gate);
            }
        }
    }

    private void Write(byte[] data, int length, int delay)
    {
        ftdi.Write(data.AsSpan(0, length));
        if (delay <= 1 || !needsWait) return;
        // Standard hardware stalls for 100 microseconds after reset. The Plus
        // hardware handles the stall itself. Millisecond sleeps are too coarse.
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start).TotalMicroseconds < delay) Thread.SpinWait(32);
    }

    internal void Flush()
    {
        if (count != 0) Submit(1);
        if (worker == null) return;
        lock (gate)
        {
            while (writing && failure == null) Monitor.Wait(gate);
            ThrowIfFailed();
        }
    }

    internal void Finish()
    {
        try
        {
            if (reported) return;
            ThrowIfFailed();
            Put(0xff, 100); // exSID_exit resets both chips
            if (worker != null) Put(0x9d, -1); // last delay byte ends the output thread
        }
        finally
        {
            if (worker != null)
            {
                lock (gate)
                {
                    stop = true;
                    Monitor.PulseAll(gate);
                }
                worker.Join();
            }
        }
        ThrowIfFailed();
    }
}
