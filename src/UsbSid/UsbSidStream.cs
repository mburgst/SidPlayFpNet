// SPDX-License-Identifier: GPL-3.0-or-later
// C# port, 2026-12-29, of USBSID-Pico-driver in libsidplayfp 3.3.0.
// src/builders/usbsid-builder/driver/src/USBSID{,_Manager}.{h,cpp}
// Copyright (C) 2024-2026 LouD. Distributed without warranty.

using System.Buffers.Binary;

namespace SidPlayFp;

/// <summary>Most recent sample for one board-local SID. Frames is zero until its first update.</summary>
public readonly record struct UsbSidStreamState(uint Frames, ushort Tick, byte Flags, uint Cycles, uint Processed);

/// <summary>
/// Invoked on the receive loop after updating the cache. The frame is borrowed
/// for this call only. Keep the callback short and do not change playback or
/// stream settings from it. Cache queries are safe.
/// </summary>
public delegate void UsbSidStreamCallback(ReadOnlySpan<byte> frame);

public sealed partial class UsbSidTransport
{
    /// <summary>
    /// Start or restart a board stream. Rate zero selects the firmware default,
    /// mask zero selects all configured SIDs. Returns 0 on success or -1 on failure.
    /// </summary>
    public int StreamStart(int board, int rateHz = 0, byte sidMask = 0) =>
        Board(board)?.StreamStart(rateHz, sidMask) ?? -1;

    /// <summary>Return the number of boards that accepted the stream request.</summary>
    public int StreamStartAll(int rateHz = 0)
    {
        int count = 0;
        foreach (var port in ports)
            if (port.StreamStart(rateHz, 0) == 0) count++;
        return count;
    }

    public int StreamStop(int board) => Board(board)?.StreamStop() ?? -1;
    public void StreamStopAll() { foreach (var port in ports) port.StreamStop(); }
    public bool StreamRunning(int board) => Board(board)?.StreamRunning == true;
    public uint StreamErrors(int board) => Board(board)?.StreamErrors ?? 0;

    /// <summary>
    /// Read the 16-byte firmware information block. Byte 10 identifies the
    /// active session. A reply of at least 11 bytes is sufficient for success.
    /// </summary>
    public int StreamQuery(int board, Span<byte> info) => Board(board)?.StreamQuery(info) ?? -1;

    /// <summary>Read a board-local register from the cache. Bits 5–6 select the SID. No data returns -1.</summary>
    public int ReadCached(int logicalSid, byte register) => Route(logicalSid)?.ReadCached(register) ?? -1;

    /// <summary>Copy all four 32-byte register blocks. Returns a mask of SIDs with data or -1.</summary>
    public int GetSidMemory(int board, Span<byte> memory) => Board(board)?.GetSidMemory(memory) ?? -1;

    public bool GetStreamState(int board, int sid, out UsbSidStreamState state)
    {
        state = default;
        return Board(board)?.GetStreamState(sid, out state) == true;
    }

    public void SetStreamCallback(int board, UsbSidStreamCallback? callback) =>
        Board(board)?.SetStreamCallback(callback);
}

internal sealed partial class UsbSidPort
{
    private const byte StreamInterface = 7, StreamEndpoint = 0x87;
    private readonly Lock cacheLock = new();
    private readonly UsbSidStreamState[] states = new UsbSidStreamState[4];
    private readonly byte[] memory = new byte[128];
    private UsbSidStreamCallback? callback;
    private volatile Capture? capture;
    private int errors;

    internal bool StreamRunning => capture?.Running == true;
    internal uint StreamErrors => unchecked((uint)Volatile.Read(ref errors));

    private static bool TransferFailure(Exception error) =>
        error is IOException or TimeoutException or NotSupportedException or UnauthorizedAccessException;

    private static int QueryInfo(ISidUsbConnection pipe, Span<byte> info)
    {
        info[..16].Clear();
        return pipe.ControlIn(0xc1, 0x12, 0, StreamInterface, info[..16], 1000) >= 11 ? 0 : -1;
    }

    internal int StreamQuery(Span<byte> info)
    {
        if (info.Length < 16) return -1;
        try
        {
            if (capture is { } current) return QueryInfo(current.Pipe, info);
            using var pipe = connection.OpenInterface(StreamInterface);
            return QueryInfo(pipe, info);
        }
        catch (Exception error) when (TransferFailure(error))
        {
            if (Disconnected(error)) lost = true;
            return -1;
        }
    }

    internal int StreamStart(int rateHz, byte sidMask)
    {
        if (lost || (uint)rateHz > ushort.MaxValue) return -1;
        StreamStop();
        ISidUsbConnection? pipe = null;
        try
        {
            features = -1;
            int flags = Features;
            if (flags < 0 || (flags & (int)UsbSidFeatures.SidStream) == 0) return -1;
            pipe = connection.OpenInterface(StreamInterface);
            Span<byte> info = stackalloc byte[16];
            if (QueryInfo(pipe, info) != 0) return -1;

            var current = new Capture(this, pipe, unchecked((byte)(info[10] + 1)));
            pipe = null; // Capture now owns the claimed interface.
            lock (cacheLock)
            {
                Array.Clear(states);
                Array.Clear(memory);
                Volatile.Write(ref errors, 0);
                capture = current;
            }
            current.Start(rateHz, sidMask);
            return 0;
        }
        catch (Exception error) when (TransferFailure(error))
        {
            if (Disconnected(error)) lost = true;
            StreamStop();
            return -1;
        }
        finally { pipe?.Dispose(); }
    }

    internal int StreamStop()
    {
        Capture? previous;
        lock (cacheLock)
        {
            previous = capture;
            capture = null;
        }
        previous?.Dispose();
        return 0;
    }

    internal int ReadCached(byte register)
    {
        lock (cacheLock)
            return states[(register >> 5) & 3].Frames == 0 ? -1 : memory[register & 0x7f];
    }

    internal int GetSidMemory(Span<byte> destination)
    {
        if (destination.Length < 128) return -1;
        lock (cacheLock)
        {
            int mask = 0;
            for (int i = 0; i < states.Length; i++)
                if (states[i].Frames != 0) mask |= 1 << i;
            memory.CopyTo(destination);
            return mask;
        }
    }

    internal bool GetStreamState(int sid, out UsbSidStreamState state)
    {
        if ((uint)sid >= 4)
        {
            state = default;
            return false;
        }
        lock (cacheLock) state = states[sid];
        return true;
    }

    internal void SetStreamCallback(UsbSidStreamCallback? handler)
    {
        lock (cacheLock) callback = handler;
    }

    private void Accept(Capture source, ReadOnlySpan<byte> frame)
    {
        if (frame.Length != 63 || frame[0] != 0x53 || frame[48] != source.Session) return;
        UsbSidStreamCallback? handler;
        lock (cacheLock)
        {
            if (source != capture) return;
            int sid = frame[1] & 3;
            frame.Slice(12, 32).CopyTo(memory.AsSpan(32 * sid));
            states[sid] = new(unchecked(states[sid].Frames + 1),
                BinaryPrimitives.ReadUInt16LittleEndian(frame[2..]), (byte)(frame[1] & 0xe0),
                BinaryPrimitives.ReadUInt32LittleEndian(frame[4..]),
                BinaryPrimitives.ReadUInt32LittleEndian(frame[8..]));
            handler = callback;
        }
        handler?.Invoke(frame);
    }

    /// <summary>
    /// Four independent IN transfers stay queued. The receive loop awaits
    /// them in submission order so a scheduling delay cannot reorder frames.
    /// </summary>
    private sealed class Capture(UsbSidPort owner, ISidUsbConnection pipe, byte session) : IDisposable
    {
        private readonly CancellationTokenSource cancel = new();
        private readonly Queue<(byte[] Buffer, ValueTask<int> Result)> pending = new(4);
        private Task? pump;
        private int live;

        internal byte Session => session;
        internal ISidUsbConnection Pipe => pipe;
        internal bool Running => Volatile.Read(ref live) > 0;

        private void Submit(byte[] buffer) =>
            pending.Enqueue((buffer, pipe.ReadAsync(StreamEndpoint, buffer, cancel.Token)));

        internal void Start(int rateHz, byte mask)
        {
            for (int i = 0; i < 4; i++)
            {
                Submit(new byte[64]);
                live++;
            }
            pump = Task.Run(Receive);
            pipe.ControlOut(0x41, 0x10, 0, StreamInterface,
                [(byte)rateHz, (byte)(rateHz >> 8), (byte)(mask & 15), 0], 1000);
        }

        private async Task Receive()
        {
            while (pending.TryDequeue(out var read))
            {
                bool again = true;
                try
                {
                    int length = await read.Result.ConfigureAwait(false);
                    if (length == 63) owner.Accept(this, read.Buffer.AsSpan(0, length));
                }
                catch (TimeoutException) { }
                catch (OperationCanceledException) { again = false; }
                catch (Exception error)
                {
                    if (Disconnected(error)) owner.lost = true;
                    if (owner.capture == this) Interlocked.Increment(ref owner.errors);
                    again = false;
                }

                if (again && owner.capture == this && !owner.lost)
                {
                    try
                    {
                        Submit(read.Buffer);
                        continue;
                    }
                    catch (Exception error)
                    {
                        if (Disconnected(error)) owner.lost = true;
                        if (owner.capture == this) Interlocked.Increment(ref owner.errors);
                    }
                }
                Interlocked.Decrement(ref live);
            }
        }

        public void Dispose()
        {
            try
            {
                if (!owner.lost) pipe.ControlOut(0x41, 0x11, 0, StreamInterface, [], 1000);
            }
            catch (Exception error) when (TransferFailure(error))
            {
                if (Disconnected(error)) owner.lost = true;
            }
            finally
            {
                try
                {
                    cancel.Cancel();
                    // A partial startup can leave submitted transfers without a pump.
                    pump ??= Task.Run(Receive);
                    if (!pump.Wait(TimeSpan.FromSeconds(1))) pipe.AbortPipe(StreamEndpoint);
                }
                finally
                {
                    pipe.Dispose();
                    cancel.Dispose();
                }
            }
        }
    }
}
