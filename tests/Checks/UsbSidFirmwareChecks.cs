// SPDX-License-Identifier: GPL-3.0-or-later
// Synthetic UF2 blocks and a temporary directory. Never enumerate or open a device.
using SidPlayFp;
using System.Security.Cryptography;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Checks;

internal static class UsbSidFirmwareChecks
{
    private const uint Rp2040 = 0xe48bff56, Rp2350 = 0xe48bff59;
    private const string Pico = "UF2 Bootloader v3.0\r\nModel: Raspberry Pi RP2\r\nBoard-ID: RPI-RP2\r\n";
    private const string Pico2 = "UF2 Bootloader v1.0\nModel: Raspberry Pi RP2350\nBoard-ID: RP2350\n";

    internal static void Run()
    {
        foreach (uint family in new[] { Rp2040, Rp2350, Rp2350 + 1, Rp2350 + 2 })
        {
            var image = UsbSidFirmware.Validate(Blocks(family));
            Check(image.FamilyId == family && image.BlockCount == 3 && image.PayloadBytes == 768);
            Check(image.Target == (family == Rp2040 ? UsbSidFirmwareTarget.Rp2040 : UsbSidFirmwareTarget.Rp2350));
            Check(!image.HasRp2350Workaround);
            byte[] sparse = Blocks(family);
            Word(sparse, 2 * 512 + 12, family == Rp2040 ? 0x101fff00u : 0x103fff00u);
            UsbSidFirmware.Validate(sparse);
        }
        foreach (bool tagged in new[] { true, false })
        {
            var image = UsbSidFirmware.Validate(Blocks(Rp2350, prefix: true, tagged));
            Check(image.HasRp2350Workaround && image.BlockCount == 3 && image.FamilyId == Rp2350);
        }

        Reject([]);
        Reject(Blocks(Rp2040)[..^1]);
        Reject(Blocks(Rp2040)[..^512]);
        Reject(new byte[8 * 1024 * 1024 + 1024]);
        Reject(Blocks(0xe48bff58));
        Reject(Blocks(0xe48bff57));
        Reject(Blocks(0xffffffff));
        Reject(Blocks(Rp2040, prefix: true));
        Reject(Blocks(Rp2350, prefix: true)[..512]);
        foreach (var (offset, value) in new (int, uint)[]
        {
            (0, 0), (4, 1), (508, 0), (8, 0), (8, 0x2001), (8, 0xa000), (8, 0x3000),
            (12, 0x10000100), (16, 0), (16, 257), (20, 1), (24, uint.MaxValue),
            (512 + 12, 0x10000000), (512 + 12, 0x10000101), (512 + 12, 0xffffff00),
            (512 + 12, 0x20000000), (512 + 20, 0), (512 + 24, 4), (512 + 28, Rp2350),
            (1024 + 12, 0x10200000), (1024 + 508, 0)
        })
            Corrupt(Blocks(Rp2040), offset, value);
        Corrupt(Blocks(Rp2350), 1024 + 12, 0x10400000);
        foreach (int offset in new[] { 0, 4, 8, 12, 16, 20, 24, 28, 32, 287, 288, 292, 508 })
            Corrupt(Blocks(Rp2350, prefix: true), offset, 0xffffffff);
        Corrupt(Blocks(Rp2350, prefix: true), 12, 0x10000000);

        var temp = Directory.CreateTempSubdirectory("SidPlayFpNet-UF2-");
        try
        {
            // macOS commonly places TMPDIR below /var, a link to /private/var.
            // Resolve only the synthetic volume. The real writer must reject aliases.
            string physical = PhysicalPath(temp);
            if (physical != temp.FullName)
            {
                var test = UsbSidFirmware.Validate(Blocks(Rp2040));
                File.WriteAllText(Path.Combine(physical, "INFO_UF2.TXT"), Pico);
                Throws<IOException>(() => test.CopyToBootsel(temp.FullName, "RPI-RP2", true, _ => true));
                Check(!File.Exists(Path.Combine(physical, "USBSID.UF2")));
                File.Delete(Path.Combine(physical, "INFO_UF2.TXT"));
            }
            TestCopy(physical, Rp2040, Pico);
            TestCopy(physical, Rp2350, Pico2);
        }
        finally
        {
            foreach (string name in new[] { "INFO_UF2.TXT", "USBSID.UF2", "local.uf2" })
                File.Delete(Path.Combine(temp.FullName, name));
            temp.Delete();
        }
        Console.WriteLine("USBSID-Pico firmware: synthetic UF2 validation and simulated BOOTSEL copies passed.");
    }

    private static string PhysicalPath(DirectoryInfo directory)
    {
        if (directory.Parent == null) return directory.FullName;
        var path = new DirectoryInfo(Path.Combine(PhysicalPath(directory.Parent), directory.Name));
        return path.ResolveLinkTarget(true)?.FullName ?? path.FullName;
    }

    private static void TestCopy(string root, uint family, string marker)
    {
        string info = Path.Combine(root, "INFO_UF2.TXT");
        string target = Path.Combine(root, "USBSID.UF2");
        string source = Path.Combine(root, "local.uf2");
        byte[] bytes = Blocks(family, family == Rp2350);
        File.WriteAllBytes(source, bytes);
        UsbSidFirmware image = UsbSidFirmware.Load(source);
        UsbSidFirmware captured = UsbSidFirmware.Validate(bytes);
        Check(image.Sha256 == Convert.ToHexString(SHA256.HashData(bytes)));
        bytes.AsSpan().Clear();
        File.WriteAllBytes(source, bytes);
        Throws<InvalidDataException>(() => UsbSidFirmware.Load(source));
        Throws<ArgumentException>(() => UsbSidFirmware.Load(info));

        string id = family == Rp2040 ? "RPI-RP2" : "RP2350";
        Check(image.ExpectedBoardId == id);
        bool IsMount(string path) => path == root;
        void Copy() => image.CopyToBootsel(root, id, true, IsMount);
        Throws<InvalidOperationException>(() => image.CopyToBootsel(root, id, false));
        Throws<InvalidDataException>(() => image.CopyToBootsel(root, id.ToLowerInvariant(), true, IsMount));
        Throws<ArgumentException>(() => image.CopyToBootsel("relative", id, true, IsMount));
        Throws<ArgumentException>(() => image.CopyToBootsel(@"\\host\share", id, true, IsMount));
        Throws<ArgumentException>(() => image.CopyToBootsel(Path.Combine(root, "sub", ".."), id, true, IsMount));
        Throws<IOException>(() => image.CopyToBootsel(root, id, true, _ => false));
        Throws<FileNotFoundException>(Copy);

        foreach (string bad in new[]
        {
            "", new string('x', 513), family == Rp2040 ? Pico2 : Pico,
            marker + $"Board-ID: {id}\n", marker.Replace(id, id + "-suffix"),
            marker.Replace("Raspberry", "Other"), marker.Replace("Bootloader", "Storage"),
            marker.Replace("Board-ID:", "Board-ID: X\nBoard-ID:"), marker + "\0"
        })
        {
            File.WriteAllText(info, bad);
            Throws<InvalidDataException>(Copy);
            Check(!File.Exists(target));
        }
        File.WriteAllText(info, marker);
        int checks = 0;
        Throws<IOException>(() => image.CopyToBootsel(root, id, true, _ => ++checks == 1));
        Check(!File.Exists(target) || new FileInfo(target).Length == 0);
        File.Delete(target);
        Copy();
        byte[] expected = Blocks(family, family == Rp2350);
        Check(File.ReadAllBytes(target).AsSpan().SequenceEqual(expected));
        File.WriteAllBytes(target, [1, 2, 3]);
        Throws<IOException>(Copy);
        Check(File.ReadAllBytes(target) is [1, 2, 3]);
        File.Delete(target);
        captured.CopyToBootsel(root, id, true, IsMount);
        Check(File.ReadAllBytes(target).AsSpan().SequenceEqual(expected));
        File.Delete(target);
        File.Delete(info);
    }

    private static byte[] Blocks(uint family, bool prefix = false, bool tagged = true)
    {
        var bytes = new byte[(prefix ? 4 : 3) * 512];
        for (int i = prefix ? -1 : 0; i < 3; i++)
        {
            Span<byte> block = bytes.AsSpan((prefix ? i + 1 : i) * 512, 512);
            Word(block, 0, 0x0a324655);
            Word(block, 4, 0x9e5d5157);
            Word(block, 8, i < 0 && tagged ? 0xa000u : 0x2000u);
            Word(block, 12, i < 0 ? 0x10ffff00u : (uint)(0x10000000 + 256 * i));
            Word(block, 16, 256);
            Word(block, 20, i < 0 ? 0u : (uint)i);
            Word(block, 24, i < 0 ? 2u : 3u);
            Word(block, 28, i < 0 ? 0xe48bff57u : family);
            block.Slice(32, 256).Fill(i < 0 ? (byte)0xef : (byte)(0x71 + i));
            if (i < 0 && tagged) Word(block, 288, 0x9957e304);
            Word(block, 508, 0x0ab16f30);
        }
        return bytes;
    }

    private static void Word(Span<byte> bytes, int offset, uint value) => WriteUInt32LittleEndian(bytes[offset..], value);
    private static void Corrupt(byte[] bytes, int offset, uint value) { Word(bytes, offset, value); Reject(bytes); }
    private static void Reject(byte[] bytes) => Throws<InvalidDataException>(() => UsbSidFirmware.Validate(bytes));
    private static void Check(bool success)
    {
        if (!success) throw new InvalidDataException("USBSID-Pico firmware check failed.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} in firmware checks.");
    }
}
