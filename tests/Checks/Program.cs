// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using Checks;
using SidPlayFp;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["--hvsc-audio-checks", var probe])
{
    HvscAudioChecks.Run(probe);
    Console.WriteLine("PASS HVSC audio comparison, deliberate mismatches, failed requests and resume");
    return 0;
}
if (args is ["--hvsc-audio", ..])
{
    try { return HvscAudio.Run(args); }
    catch (Exception ex) when (ex is IOException or ArgumentException or FormatException or OverflowException or
        InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine(ex.Message);
        return 2;
    }
}
if (args is ["--usbsid-extended", var extended])
{
    UsbSidExtendedReferenceChecks.Run(extended);
    return 0;
}
if (args is ["--formats"])
{
    FormatChecks.Run();
    return 0;
}
if (args is ["--exsid-usb", var exsid])
{
    ExSidUsbChecks.Run(exsid);
    return 0;
}
if (args is ["--usbsid-usb", var usbsid])
{
    UsbSidReferenceChecks.Run(usbsid);
    return 0;
}
if (args is ["--winusb-test", var fixture])
{
    SystemUsbChecks.WinUsb(fixture);
    return 0;
}
if (args is ["--usb"])
{
    SystemUsbChecks.Run();
    ExSidUsbChecks.Run();
    UsbSidUsbChecks.Run();
    UsbSidReferenceChecks.Run();
    UsbSidExtendedChecks.Run();
    UsbSidExtendedReferenceChecks.Run();
    UsbSidFirmwareChecks.Run();
    return 0;
}
if (args is ["--controls", var controls])
{
    ControlChecks.Run(controls);
    return 0;
}
if (args is ["--info", var info, var romDirectory])
{
    InfoChecks.Run(info, romDirectory);
    return 0;
}
if (args is ["--hardware-reference", var hardware])
{
    HardwareChecks.Run(hardware);
    return 0;
}
if (args is ["--hvsc", var dbExe, var stilExe, var hvsc])
{
    string root = Path.GetFullPath(hvsc);
    DatabaseChecks.Local(dbExe, root);
    StilChecks.Local(stilExe, root);
    return 0;
}
if (args is ["--catalog", var formats, var database, var stil])
{
    DatabaseChecks.Run(database);
    StilChecks.Run(stil);
    FormatChecks.Run(formats);
    return 0;
}
if (args is ["--programs", var programs, var k, var b, var c])
{
    PlayerReference.Programs(programs, [k, b, c]);
    return 0;
}
if (args is ["--mus", var mus])
{
    PlayerReference.Mus(mus);
    return 0;
}
if (args is ["--player", string player])
{
    PlayerReference.Run(player);
    return 0;
}
if (args is ["--expansions", var reference])
{
    PlayerReference.Expansions(reference);
    return 0;
}
if (args is ["--synthesis", var lite, var opl])
{
    SidLiteChecks.Run(lite);
    OplChecks.Run(opl);
    return 0;
}
if (args is ["--rom-library" or "--lite-rom-library", var exe, var count, var kernal, var basic, var chars, .. var tunes] && tunes.Length > 0)
{
    PlayerReference.Local(exe, int.Parse(count), tunes, [kernal, basic, chars],
        args[0] == "--lite-rom-library" ? SidEngine.SidLite : SidEngine.ReSidFp);
    return 0;
}
if (args is ["--library" or "--lite-library", string native, string blocks, .. var files] && files.Length != 0)
{
    PlayerReference.Local(native, int.Parse(blocks), files, engine:
        args[0] == "--lite-library" ? SidEngine.SidLite : SidEngine.ReSidFp);
    return 0;
}
if (args is ["--devices", string cpu, string cia])
{
    CpuChecks.Run(cpu);
    CiaChecks.Run(cia);
    return 0;
}
if (args is not ([] or ["--reference", _]))
{
    Console.Error.WriteLine("Local audio: Checks --hvsc-audio reference root report-dir [options] | --hvsc-audio-checks reference");
    Console.Error.WriteLine("USB: Checks [--usb | --exsid-usb exe | --usbsid-usb exe | --usbsid-extended exe | --winusb-test fixture.dll]");
    Console.Error.WriteLine("Usage: Checks [--reference exe | --controls exe | --info exe rom-directory | --hardware-reference exe | --player exe | --expansions exe | --mus exe | --programs exe kernal basic chars | --catalog formats-exe database-exe stil-exe | --hvsc database-exe stil-exe root | --devices cpu-exe cia-exe | --synthesis lite-exe opl-exe | --[lite-][rom-]library exe blocks [kernal basic chars] files...]");
    return 2;
}

int failures = 0;
Run("Digital", DigitalChecks.Run);
Run("Envelope", EnvelopeChecks.Run);
Run("Waveform", WaveformChecks.Run);
Run("Tune", TuneChecks.Run);
Run("Formats", FormatChecks.Run);
Run("Songlengths", DatabaseChecks.Run);
Run("STIL", StilChecks.Run);
Run("Event scheduler", SchedulerChecks.Run);
Run("MOS6510", CpuChecks.Run);
Run("CIA", CiaChecks.Run);
Run("VIC-II", VicChecks.Run);
Run("SIDLite", SidLiteChecks.Run);
Run("FM OPL", OplChecks.Run);
Run("Streaming and C64 memory", PlayerChecks.Run);
Run("Player controls", () => ControlChecks.Run(null));
Run("Builder devices", BuilderChecks.Run);
Run("Player information", () => InfoChecks.Run());
Run("Hardware commands", HardwareChecks.Run);
Run("System USB", SystemUsbChecks.Run);
Run("exSID USB", ExSidUsbChecks.Run);
Run("USBSID transport", UsbSidUsbChecks.Run);
Run("USBSID USB", UsbSidReferenceChecks.Run);
Run("USBSID board features", UsbSidExtendedChecks.Run);
Run("USBSID stream and onboard player", UsbSidExtendedReferenceChecks.Run);
Run("USBSID firmware", UsbSidFirmwareChecks.Run);
Run("Resampling", ResamplerChecks.Run);
Run("Audio", AudioChecks.Run);
Run("Save and restore", StateChecks.Run);
if (args.Length == 2)
    Run("Filter tables", () => FilterTableChecks.Run(args[1]));
Run("Reference", () => ReferenceChecks.Run(args.Length == 2 ? args[1] : null));
Run("PCM", () => PcmReference.Run(args.Length == 2 ? args[1] : null));
Run("Player", () => PlayerReference.Run(args.Length == 2 ? args[1] : null));
Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} groups failed.");
return failures == 0 ? 0 : 1;

void Run(string group, Action check)
{
    try
    {
        check();
        Console.WriteLine($"PASS {group}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {group}: {ex}");
    }
}
