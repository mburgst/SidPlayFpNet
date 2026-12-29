// SPDX-License-Identifier: GPL-3.0-or-later
// 2026-12-29: Managed UF2 support for USBSID-Pico. Format references in docs/FIRMWARE.md.
using System.Security.Cryptography;
using static System.Buffers.Binary.BinaryPrimitives;

namespace SidPlayFp;

public enum UsbSidFirmwareTarget { Rp2040, Rp2350 }

/// <summary>A structurally validated, privately owned UF2 image. Validation
/// identifies the processor family. Verify the source and board variant separately.</summary>
public sealed partial class UsbSidFirmware
{
    private const int BlockSize = 512;
    private const int PayloadSize = 256;
    private const uint FlashBase = 0x10000000;
    private const uint PicoFlash = 2 * 1024 * 1024;
    private const uint Pico2Flash = 4 * 1024 * 1024;
    private const uint FamilyPresent = 0x2000;
    private const uint ExtensionsPresent = 0x8000;
    private const uint AbsoluteFamily = 0xe48bff57;
    private readonly byte[] image;

    public UsbSidFirmwareTarget Target { get; }
    public uint FamilyId { get; }
    public string ExpectedBoardId => Target == UsbSidFirmwareTarget.Rp2040 ? "RPI-RP2" : "RP2350";
    public string Sha256 { get; }
    /// <summary>Number of flash payload blocks, excluding the optional RP2350-E10 prefix.</summary>
    public int BlockCount { get; }
    public int PayloadBytes => BlockCount * PayloadSize;
    public bool HasRp2350Workaround { get; }

    /// <summary>Read and validate a local .uf2 file without accessing a destination.</summary>
    public static UsbSidFirmware Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.GetExtension(path).Equals(".uf2", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .uf2 file.", nameof(path));
        using var stream = File.OpenRead(path);
        long length = stream.Length;
        CheckLength(length);
        byte[] bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("UF2 file changed while reading.");
        return new UsbSidFirmware(bytes);
    }

    /// <summary>Copy and validate the supplied UF2 bytes. The captured image is
    /// the exact sequence subsequently sent by CopyToBootsel.</summary>
    public static UsbSidFirmware Validate(ReadOnlySpan<byte> uf2)
    {
        CheckLength(uf2.Length);
        return new UsbSidFirmware(uf2.ToArray());
    }

    private static void CheckLength(long length)
    {
        if (length <= 0 || length % BlockSize != 0 ||
            length > (Pico2Flash / PayloadSize + 1) * BlockSize)
            throw new InvalidDataException("Expected a bounded sequence of 512-byte UF2 blocks.");
    }

    private UsbSidFirmware(byte[] bytes)
    {
        image = bytes;
        ReadOnlySpan<byte> blocks = image;
        if (Word(blocks, 28) == AbsoluteFamily)
        {
            CheckWorkaround(blocks[..BlockSize]);
            HasRp2350Workaround = true;
            blocks = blocks[BlockSize..];
            if (blocks.IsEmpty) throw new InvalidDataException("Missing RP2350 firmware blocks.");
        }

        FamilyId = Word(blocks, 28);
        Target = FamilyId switch
        {
            0xe48bff56 when !HasRp2350Workaround => UsbSidFirmwareTarget.Rp2040,
            0xe48bff59 or 0xe48bff5a or 0xe48bff5b => UsbSidFirmwareTarget.Rp2350,
            _ => throw new InvalidDataException("Unsupported or inconsistent UF2 family.")
        };
        uint flashSize = Target == UsbSidFirmwareTarget.Rp2040 ? PicoFlash : Pico2Flash;
        BlockCount = blocks.Length / BlockSize;
        uint previous = 0;
        for (int i = 0; i < BlockCount; i++, blocks = blocks[BlockSize..])
        {
            ReadOnlySpan<byte> block = blocks[..BlockSize];
            if (!ValidHeader(block) || Word(block, 8) != FamilyPresent || Word(block, 28) != FamilyId ||
                Word(block, 20) != i || Word(block, 24) != BlockCount)
                throw new InvalidDataException($"Invalid UF2 header, family or sequence at block {i}.");
            uint address = Word(block, 12);
            if (address < FlashBase || address > FlashBase + flashSize - PayloadSize ||
                address % PayloadSize != 0 || address <= previous || (i == 0 && address != FlashBase))
                throw new InvalidDataException($"Invalid Pico flash address at block {i}.");
            previous = address;
        }
        Sha256 = Convert.ToHexString(SHA256.HashData(image));
    }

    private static uint Word(ReadOnlySpan<byte> block, int offset) => ReadUInt32LittleEndian(block[offset..]);

    private static bool ValidHeader(ReadOnlySpan<byte> block) =>
        Word(block, 0) == 0x0a324655 && Word(block, 4) == 0x9e5d5157 &&
        Word(block, 508) == 0x0ab16f30 && Word(block, 16) == PayloadSize;

    // picotool can prepend an independent RP2350-E10 block numbered 0 of 2.
    // Accept only its default location and filler, never arbitrary absolute writes.
    private static void CheckWorkaround(ReadOnlySpan<byte> block)
    {
        uint flags = Word(block, 8);
        bool tagged = flags == (FamilyPresent | ExtensionsPresent);
        if (!ValidHeader(block) || (!tagged && flags != FamilyPresent) ||
            Word(block, 12) != 0x10ffff00 || Word(block, 20) != 0 || Word(block, 24) != 2 ||
            block.Slice(32, PayloadSize).ContainsAnyExcept((byte)0xef) ||
            (tagged && Word(block, 288) != 0x9957e304) ||
            block[(tagged ? 292 : 288)..508].ContainsAnyExcept((byte)0))
            throw new InvalidDataException("Invalid RP2350-E10 prefix.");
    }
}
