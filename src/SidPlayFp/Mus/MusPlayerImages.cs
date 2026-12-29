// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;

namespace SidPlayFp;

/// <summary>Caller-supplied 6510 guest programs for MUS and stereo MUS/STR.
/// Each image includes its two-byte C64 load address and excludes the o65 header.</summary>
public sealed class MusPlayerImages
{
    internal byte[] Player1 { get; }
    internal byte[] Player2 { get; }

    public MusPlayerImages(ReadOnlySpan<byte> mono, ReadOnlySpan<byte> stereo)
    {
        Player1 = Validate(mono, 0xe000);
        Player2 = Validate(stereo, 0xf000);
    }

    /// <summary>Load the two binary images prepared by tools/Import-Mus.ps1.</summary>
    public static MusPlayerImages Load(string directory) => new(
        File.ReadAllBytes(Path.Combine(directory, "sidplayer1.bin")),
        File.ReadAllBytes(Path.Combine(directory, "sidplayer2.bin")));

    private static byte[] Validate(ReadOnlySpan<byte> image, ushort address)
    {
        if (image.Length is < 0xc84 or > 4098 ||
            BinaryPrimitives.ReadUInt16LittleEndian(image) != address ||
            image[2 + 0xc6d] != 0xa2 || image[2 + 0xc6f] != 0xa0)
            throw new InvalidDataException($"Unsupported MUS player layout for ${address:x4}.");
        return image.ToArray();
    }
}
