// SPDX-License-Identifier: GPL-3.0-or-later
// C# port, 2026-12-29, of USBSID-Pico-driver in libsidplayfp 3.3.0.
// src/builders/usbsid-builder/driver/src/USBSID{,_Manager}.{h,cpp}
// Copyright (C) 2024-2026 LouD. Distributed without warranty.

using System.Buffers.Binary;

namespace SidPlayFp;

[Flags]
public enum UsbSidFeatures : byte
{
    None = 0, Rp2350 = 0x01, RgbVu = 0x04, Network = 0x10,
    NetworkSidDevice = 0x20, SidStream = 0x40, Emulator = 0x80
}

public enum UsbSidFileType : byte { Stdin, Sid, Prg }
public enum UsbSidPlayerCommand : byte { Start = 0xe1, Stop, Pause, Next, Previous, Two }

public sealed partial class UsbSidTransport
{
    /// <summary>Check all requested firmware feature bits. An unavailable board returns false.</summary>
    public bool SupportsFeature(int board, UsbSidFeatures feature)
    {
        int mask = GetFeatures(board);
        return mask >= 0 && (mask & (byte)feature) == (byte)feature;
    }

    /// <summary>
    /// Transfer file bytes to the onboard player without starting playback.
    /// Returns bytes sent or -1 on failure. As in the board protocol the final
    /// size field carries only the low 16 bits. Check the Emulator feature before use.
    /// </summary>
    public int UploadTune(int board, ReadOnlySpan<byte> data, UsbSidFileType fileType = UsbSidFileType.Sid) =>
        Enum.IsDefined(fileType) ? Board(board)?.UploadTune(data, fileType) ?? -1 : -1;

    /// <summary>Set the maximum play time. Player writes return 6 on success or -1 on failure.</summary>
    public int PlayerSetPlaytime(int board, uint milliseconds)
    {
        Span<byte> command = stackalloc byte[6];
        command[0] = 0xd2;
        command[1] = 0xd4;
        BinaryPrimitives.WriteUInt32BigEndian(command[2..], milliseconds);
        return Board(board)?.SendPlayer(command) ?? -1;
    }

    /// <summary>Load the uploaded file and start its zero-based subtune.</summary>
    public int PlayerLoad(int board, byte subtune) =>
        Board(board)?.SendPlayer([0xd2, 0xe0, 0, subtune, 0, 0]) ?? -1;

    public int PlayerCommand(int board, UsbSidPlayerCommand command) => Enum.IsDefined(command)
        ? Board(board)?.SendPlayer([0xd2, (byte)command, 0, 0, 0, 0]) ?? -1 : -1;

    /// <summary>Use chip 1–4 and voice 1–3. Zero selects all chips or all voices.</summary>
    public int PlayerMute(int board, byte chip, byte voice, bool mute) =>
        Board(board)?.SendPlayer([0xd2, 0xe9, chip, voice, mute ? (byte)1 : (byte)0, 0]) ?? -1;

    /// <summary>
    /// Match the driver's C long return value, including signed wrap on Windows
    /// and on 32-bit targets. Failure returns -1. Use TryGetPlayerTime for the
    /// full unsigned counter and an unambiguous success indication.
    /// </summary>
    public long PlayerTime(int board)
    {
        if (!TryGetPlayerTime(board, out uint milliseconds)) return -1;
        return OperatingSystem.IsWindows() || !Environment.Is64BitProcess
            ? unchecked((int)milliseconds) : (long)milliseconds;
    }

    public bool TryGetPlayerTime(int board, out uint milliseconds)
    {
        Span<byte> reply = stackalloc byte[4];
        bool success = Board(board)?.ReadPlayer(0xeb, reply) == true;
        milliseconds = success ? BinaryPrimitives.ReadUInt32BigEndian(reply) : 0;
        return success;
    }

    /// <summary>Read the chip mask followed by four voice masks.</summary>
    public bool PlayerMuted(int board, Span<byte> state) =>
        state.Length >= 5 && Board(board)?.ReadPlayer(0xea, state[..5]) == true;

    /// <summary>
    /// Explicitly request a reboot into the board bootloader. The device may disconnect
    /// before the transfer completes, even if the request reached it. No firmware is
    /// written. Without confirmation the method returns false without sending anything.
    /// </summary>
    public bool RequestBootloader(int board, bool confirmed) =>
        confirmed && Board(board)?.SendPlayer([0xd4, 0, 0]) == 3;
}

internal sealed partial class UsbSidPort
{
    internal int SendPlayer(ReadOnlySpan<byte> packet)
    {
        try
        {
            Send(packet);
            return packet.Length;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException) { return -1; }
    }

    internal bool ReadPlayer(byte command, Span<byte> reply) =>
        Query([0xd2, command, 0, 0, 0, 0], reply) == reply.Length;

    internal int UploadTune(ReadOnlySpan<byte> data, UsbSidFileType fileType)
    {
        // Hold the command pipe across the entire upload. The ring worker
        // must not insert ordinary register writes between upload packets.
        lock (io)
        {
            Span<byte> packet = stackalloc byte[64];
            packet.Clear();
            packet[0] = 0xd2;
            packet[1] = 0xd0;
            packet[2] = (byte)fileType;
            if (SendPlayer(packet) < 0) return -1;

            packet[1] = 0xd1;
            var remaining = data;
            while (!remaining.IsEmpty)
            {
                int n = Math.Min(62, remaining.Length);
                remaining[..n].CopyTo(packet[2..]);
                packet[(2 + n)..].Clear();
                if (SendPlayer(packet) < 0) return -1;
                remaining = remaining[n..];
            }

            packet[1] = 0xd2;
            packet[2..].Clear();
            if (SendPlayer(packet) < 0) return -1;
            packet[1] = 0xd3;
            BinaryPrimitives.WriteUInt16BigEndian(packet[2..], unchecked((ushort)data.Length));
            return SendPlayer(packet) < 0 ? -1 : data.Length;
        }
    }
}
