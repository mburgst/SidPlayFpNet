// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Win32;
using static SidPlayFp.WinUsbNative;

namespace SidPlayFp;

public static class SidUsbBus
{
    /// <summary>The Windows WinUSB backend. Other platforms require a host-supplied bus.</summary>
    public static ISidUsbBus System { get; } = OperatingSystem.IsWindows()
        ? new WinUsbBus() : new UnsupportedBus();

    private sealed class UnsupportedBus : ISidUsbBus
    {
        private static PlatformNotSupportedException Error() =>
            new("This USB backend requires Windows with WinUSB. Supply a custom transport on this OS.");
        public IReadOnlyList<SidUsbDevice> Enumerate(ushort vendorId, ushort productId) => throw Error();
        public ISidUsbConnection Open(SidUsbDevice device, params byte[] interfaces) => throw Error();
    }

    // Windows paths include components such as USBROOT(0)#USB(10)#USB(2).
    internal static readonly StringComparer LocationOrder = StringComparer.Create(
        CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    internal static bool Matches(string key, ushort vid, ushort pid)
    {
        string prefix = $"VID_{vid:X4}&PID_{pid:X4}";
        return key.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
               key.Equals(prefix + "&MI_00", StringComparison.OrdinalIgnoreCase);
    }

    internal static void Verify(SidUsbDevice expected, SidUsbDevice actual)
    {
        if (actual != expected)
            throw new IOException("USB device changed after enumeration. No SID commands were sent.");
    }
}

[SupportedOSPlatform("windows")]
internal sealed unsafe class WinUsbBus : ISidUsbBus
{
    private static readonly Guid UsbDevices = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    private static readonly PropertyKey LocationPaths = new()
    {
        Format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 37
    };

    // Windows publishes interface paths under a driver-specific GUID. Limit both
    // registry lookups and descriptor probes to the requested VID/PID pair.
    public IReadOnlyList<SidUsbDevice> Enumerate(ushort vendorId, ushort productId) =>
        Find(vendorId, productId, null);

    private static IReadOnlyList<SidUsbDevice> Find(ushort vendorId, ushort productId, byte? function)
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        if (root == null) return [];
        var results = new List<(string Location, SidUsbDevice Device)>();
        foreach (var key in root.GetSubKeyNames())
        {
            if (function.HasValue
                ? !key.Equals($"VID_{vendorId:X4}&PID_{productId:X4}&MI_{function.Value:X2}", StringComparison.OrdinalIgnoreCase)
                : !SidUsbBus.Matches(key, vendorId, productId)) continue;
            using var devices = root.OpenSubKey(key);
            if (devices == null) continue;
            foreach (var id in devices.GetSubKeyNames())
            {
                string instance = $@"USB\{key}\{id}";
                if (CM_Locate_DevNodeW(out uint node, instance, 0) != 0) continue;
                using var device = devices.OpenSubKey(id);
                if (device == null || !string.Equals(device.GetValue("Service") as string,
                    "WinUSB", StringComparison.OrdinalIgnoreCase)) continue;
                using var parameters = device.OpenSubKey("Device Parameters");
                var classes = new HashSet<Guid>();
                AddClasses(classes, parameters?.GetValue("DeviceInterfaceGUIDs"));
                AddClasses(classes, parameters?.GetValue("DeviceInterfaceGUID"));
                classes.Add(UsbDevices);

                // One instance may publish several aliases for the same interface.
                foreach (string path in classes.SelectMany(g => Paths(g, instance)))
                {
                    try
                    {
                        using var probe = new WinUsbConnection(path, probe: true);
                        SidUsbDevice found = probe.Describe(path);
                        if (found.VendorId != vendorId || found.ProductId != productId) continue;
                        results.Add((Location(node) ?? instance, found));
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException)
                    {
                        // Busy, removed, malformed or an alias that is not a WinUSB interface.
                    }
                }
            }
        }
        return results.OrderBy(item => item.Location, SidUsbBus.LocationOrder)
            .ThenBy(item => item.Device.Path, StringComparer.OrdinalIgnoreCase)
            .Select(item => item.Device).DistinctBy(d => d.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void AddClasses(HashSet<Guid> classes, object? value)
    {
        if (value is string[] values)
        {
            foreach (string item in values) AddClasses(classes, item);
        }
        else if (value is string text && Guid.TryParse(text, out var guid)) classes.Add(guid);
    }

    private static string[] Paths(Guid guid, string instance)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_Interface_List_SizeW(out uint count, guid, instance, 0) != 0 || count < 2) break;
            var data = new char[count];
            fixed (char* ptr = data)
            {
                uint status = CM_Get_Device_Interface_ListW(guid, instance, ptr, count, 0);
                if (status == 0) return new string(data).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (status != 0x1a) break; // CR_BUFFER_SMALL on hot-plug
            }
        }
        return [];
    }

    private static string? Location(uint node)
    {
        Span<char> path = stackalloc char[2048];
        uint bytes = (uint)(path.Length * sizeof(char));
        fixed (char* ptr = path)
        {
            if (CM_Get_DevNode_PropertyW(node, LocationPaths, out uint type, (byte*)ptr, ref bytes, 0) != 0 ||
                type != 0x2012 || bytes < 4) return null; // DEVPROP_TYPE_STRING_LIST
        }
        int end = path[..(int)(bytes / 2)].IndexOf('\0');
        return end <= 0 ? null : new string(path[..end]);
    }

    public ISidUsbConnection Open(SidUsbDevice device, params byte[] interfaces)
    {
        var connection = new WinUsbConnection(device.Path, probe: false);
        try
        {
            SidUsbBus.Verify(device, connection.Describe(device.Path));
            connection.Bind(interfaces);
            connection.OpenSibling = number =>
            {
                if (!device.Path.Contains("&MI_", StringComparison.OrdinalIgnoreCase)) return null;
                var candidates = Find(device.VendorId, device.ProductId, number);
                if (candidates.Count == 0) return null;
                var matches = candidates.Where(d => d.Serial == device.Serial && d.Product == device.Product).ToArray();
                if (device.Serial.Length == 0 || matches.Length != 1)
                    throw new IOException("Cannot uniquely match the USB stream to the selected board.");
                return Open(matches[0], number);
            };
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
