// SPDX-License-Identifier: GPL-3.0-or-later
// 2026-12-29: Opt-in USBSID-Pico firmware copy. See docs/FIRMWARE.md.
using System.Text;

namespace SidPlayFp;

public sealed partial class UsbSidFirmware
{
    /// <summary>Copy to an explicitly selected, already mounted BOOTSEL volume.
    /// This can replace firmware immediately. Confirm the physical board and the
    /// trusted image independently. A completed copy does not verify flashing.</summary>
    /// <param name="volumeRoot">Absolute mount root, for example E:\ on Windows.</param>
    /// <param name="expectedBoardId">Exact Board-ID observed in INFO_UF2.TXT.</param>
    /// <param name="confirmFirmwareUpdate">True only after explicit user approval.</param>
    public void CopyToBootsel(string volumeRoot, string expectedBoardId, bool confirmFirmwareUpdate) =>
        CopyToBootsel(volumeRoot, expectedBoardId, confirmFirmwareUpdate, IsBootselMount);

    // The test suite supplies a temporary-directory mount predicate. The same
    // confirmation, path checks, marker checks and exclusive create still apply.
    internal void CopyToBootsel(string volumeRoot, string expectedBoardId, bool confirmFirmwareUpdate,
        Func<string, bool> isMount)
    {
        if (!confirmFirmwareUpdate)
            throw new InvalidOperationException("Explicit firmware update confirmation is required.");
        if (expectedBoardId != ExpectedBoardId)
            throw new InvalidDataException("The selected Board-ID does not match the UF2 family.");
        ArgumentException.ThrowIfNullOrWhiteSpace(volumeRoot);
        if (!Path.IsPathFullyQualified(volumeRoot) || volumeRoot.StartsWith(@"\\", StringComparison.Ordinal) ||
            volumeRoot.StartsWith("//", StringComparison.Ordinal))
            throw new ArgumentException("Select an absolute local BOOTSEL root.", nameof(volumeRoot));

        string root = Path.TrimEndingDirectorySeparator(volumeRoot);
        if (root != Path.GetFullPath(root) || (!OperatingSystem.IsWindows() && root == "/"))
            throw new ArgumentException("Use the canonical volume root without traversal.", nameof(volumeRoot));

        VerifyMount();
        string marker = Path.Combine(root, "INFO_UF2.TXT");
        if ((File.GetAttributes(marker) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Expected a regular INFO_UF2.TXT file.");
        using var info = File.OpenRead(marker);
        CheckMarker(info);

        // A fixed 8.3 name, never derived from either the input name or Board-ID.
        // CreateNew also refuses existing files, including links, without truncation.
        using var destination = new FileStream(Path.Combine(root, "USBSID.UF2"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        VerifyMount();
        destination.Write(image);
        destination.Flush(flushToDisk: true);

        void VerifyMount()
        {
            if (!isMount(root)) throw new IOException("The selected path is not a supported BOOTSEL volume root.");
            for (DirectoryInfo? part = new DirectoryInfo(root); part != null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("BOOTSEL paths must not use symbolic links or reparse points.");
        }
    }

    private bool IsBootselMount(string root)
    {
        if (OperatingSystem.IsWindows())
        {
            if (root.Length != 3 || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != '\\') return false;
            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Removable && drive.IsReady &&
                drive.VolumeLabel == ExpectedBoardId && IsFat(drive);
        }

        // Unix often reports USB mass storage as fixed and the mount path as
        // its label. Require the exact supplied mount point and a FAT filesystem.
        return DriveInfo.GetDrives().Any(drive =>
            Path.TrimEndingDirectorySeparator(drive.Name) == root &&
            drive.DriveType is DriveType.Fixed or DriveType.Removable && drive.IsReady && IsFat(drive));

        static bool IsFat(DriveInfo drive) => drive.DriveFormat.ToUpperInvariant()
            is "FAT" or "FAT12" or "FAT16" or "FAT32" or "VFAT" or "MSDOS" or "MSDOSFS";
    }

    private void CheckMarker(FileStream info)
    {
        long length = info.Length;
        if (length is <= 0 or > 512) throw new InvalidDataException("Invalid INFO_UF2.TXT size.");
        Span<byte> bytes = stackalloc byte[(int)length];
        info.ReadExactly(bytes);
        string text = Encoding.ASCII.GetString(bytes).Replace("\r\n", "\n");
        if (text.EndsWith('\n')) text = text[..^1];
        string[] lines = text.Split('\n');
        string model = Target == UsbSidFirmwareTarget.Rp2040 ? "Raspberry Pi RP2" : "Raspberry Pi RP2350";
        const string prefix = "UF2 Bootloader v";
        if (lines.Length != 3 || lines[1] != $"Model: {model}" || lines[2] != $"Board-ID: {ExpectedBoardId}" ||
            !lines[0].StartsWith(prefix, StringComparison.Ordinal) ||
            !Version.TryParse(lines[0].AsSpan(prefix.Length), out var version) ||
            lines[0] != prefix + version)
            throw new InvalidDataException("INFO_UF2.TXT does not identify the expected stock Pico bootloader.");
    }
}
