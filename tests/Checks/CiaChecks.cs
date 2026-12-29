// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Globalization;
using SidPlayFp.C64;

namespace Checks;

internal static class CiaChecks
{
    // One tools/cia-reference.cpp input line per case. Model and TOD period
    // precede the Phi2 cycle:register[=value] commands. The trace contains
    // decimal register reads and signed IRQ assertion/deassertion cycles.
    private static readonly (string Name, string Commands, string Expected)[] Cases =
    [
        ("6526 IRQ",
            "0 1000 0:4=3 1:5=0 2:d=81 3:e=1 4:4 5:4 6:4 7:4 8:4 9:4 10:d 11:d 12:4",
            "3 3 2 1 3 +9 3 129 -11 128 3"),
        ("8521 IRQ",
            "1 1000 0:4=3 1:5=0 2:d=81 3:e=1 4:4 5:4 6:4 7:4 8:4 9:4 10:d 11:d 12:4",
            "3 3 2 1 +8 3 3 129 -11 129 3"),
        ("one-shot PB6",
            "0 1000 0:4=4 1:5=0 2:e=1b 3:1 4:e 7:1 8:1 9:1 10:e 11:d 12:4 30:4",
            "191 11 191 191 255 10 1 4 4"),
        ("PB7 toggle",
            "0 1000 0:6=3 1:7=0 2:f=7 3:1 7:1 8:1 11:1 12:1 15:1 16:d",
            "255 127 127 255 255 127 2"),
        ("cascade",
            "1 1000 0:6=3 1:7=0 2:4=4 3:5=0 4:d=82 5:f=41 6:e=1 7:6 12:6 13:6 14:6 18:6 25:6 31:6 32:d 40:6 50:6 72:d",
            "3 3 3 2 2 0 +28 3 131 -33 1 +48 3 131"),
        ("long skip",
            "0 10000 0:4=ff 1:5=ff 2:e=1 3:5 1024:4 40000:5 65532:4 65538:4 65539:4 65540:d 90000:4 90001:5",
            "255 3 99 7 1 255 1 115 160"),
        ("force reload",
            "1 1000 0:4=0 1:5=1 2:e=1 150:4 151:4=23 152:5=10 153:4 154:e=11 155:4 156:4 157:5 250:4 251:5 252:e=0 260:4 500:4",
            "110 107 105 35 16 198 15 194 194"),
        ("ICR late mask",
            "0 1000 0:4=3 1:5=0 2:e=9 12:d=81 13:d=1 14:d 15:e 17:4 18:d",
            "1 8 3 0"),
        ("timer B acknowledge",
            "0 1000 0:6=3 1:7=0 2:d=82 3:f=9 7:d 9:d 10:d 12:d",
            "0 +9 128 -10 128 0"),
        ("timer B acknowledge new",
            "1 1000 0:6=3 1:7=0 2:d=82 3:f=9 7:d 9:d 10:d 12:d",
            "0 +9 130 -10 130 0"),
        ("serial",
            "0 1000 0:4=3 1:5=0 2:d=88 3:e=41 4:c=55 40:c=aa 66:d 69:d 70:d 72:d 74:d 128:d 139:d 140:c",
            "1 +69 137 -70 128 1 0 1 +133 137 -140 170"),
        ("serial direction",
            "0 1000 0:4=3 1:5=0 2:d=88 3:e=41 4:c=55 10:e=1 11:e=41 16:d 20:d",
            "1 1"),
        ("serial 4485",
            "2 1000 0:4=3 1:5=0 2:d=88 3:e=41 4:c=55 10:e=1 11:e=41 16:d 20:d",
            "+15 137 -17 1"),
        ("TOD 50Hz",
            "0 10 0:e=80 1:b=11 2:a=59 3:9=59 4:8=9 49:8 50:b 51:a 52:9 102:8 103:8 104:b 105:8",
            "9 146 0 0 0 1 146 1"),
        ("TOD 60Hz",
            "1 10 0:b=12 1:a=59 2:9=59 3:8=9 59:b 60:a 61:9 62:8 63:b 64:9 65:8 119:8 120:8",
            "146 89 89 9 129 0 0 0 1"),
        ("alarm",
            "0 10 0:f=80 1:8=1 2:b=1 3:f=0 4:d=84 5:8=0 59:8 60:8 61:d 62:d 64:d 120:8",
            "0 1 +61 132 -62 128 0 2"),
        ("ports",
            "1 1000 0:0 1:1 2:2=cc 3:0=55 4:30 5:3=55 6:1=aa 7:81 8:2 9:3 10:4 11:5 12:6 13:7 14:b 15:8",
            "255 255 119 170 204 85 255 255 255 255 1 0"),
        ("held timer and gate",
            "1 1000 0:4=0 1:5=0 2:d=81 3:e=29 4:4 5:4 6:e 7:d 20:e=19 21:4 22:4 23:e 24:d",
            "0 0 41 0 0 +22 0 8 129"),
        ("quiet cascades",
            "2 1000 0:6=ff 1:7=ff 2:4=3 3:5=0 4:f=41 5:e=1 1024:7 1025:6 4096:7 4097:6 4098:d",
            "255 1 252 1 1"),
        ("TOD mask and stop",
            "2 7 0:b=7f 1:9=ff 2:a=ff 3:8=ff 4:b 5:a 6:9 7:8 42:8 43:b=9 44:9=59 45:a=59 84:8 85:8=9 127:b 128:8 129:b 130:8",
            "31 127 127 15 0 0 16 0 16 0")
    ];

    internal static void Run() => Run(null);

    internal static void Run(string? oracle)
    {
        string[]? native = oracle == null ? null : Query(oracle);
        for (int i = 0; i < Cases.Length; ++i)
        {
            var (name, commands, expected) = Cases[i];
            if (native != null && native[i] != expected)
                throw new InvalidOperationException($"Changed native CIA trace for {name}: {native[i]}");
            string actual = Trace(commands);
            if (actual != expected)
                throw new InvalidOperationException($"CIA {name}: expected [{expected}], got [{actual}].");
        }
        CheckWiringAndReset();
        Console.WriteLine($"CIA: {Cases.Length} matching register and IRQ traces.");
    }

    private static string Trace(string commands)
    {
        string[] words = commands.Split(' ');
        var scheduler = new EventScheduler();
        var trace = new List<string>();
        var cia = new Mos652x(scheduler, state =>
            trace.Add((state ? "+" : "-") + scheduler.GetTime(Phase.Phi2).ToString(CultureInfo.InvariantCulture)));
        cia.SetModel((CiaModel)int.Parse(words[0], CultureInfo.InvariantCulture));
        cia.SetDayOfTimeRate(int.Parse(words[1], CultureInfo.InvariantCulture));
        var marker = new ScheduledEvent(static () => { });
        for (int i = 2; i < words.Length; ++i)
        {
            string[] op = words[i].Split(':', '=');
            int cycle = int.Parse(op[0], CultureInfo.InvariantCulture);
            scheduler.Schedule(marker, cycle - scheduler.GetTime(Phase.Phi2), Phase.Phi2);
            while (scheduler.IsPending(marker))
                scheduler.Clock();
            byte address = Convert.ToByte(op[1], 16);
            if (op.Length == 3)
                cia.Write(address, Convert.ToByte(op[2], 16));
            else
                trace.Add(cia.Read(address).ToString(CultureInfo.InvariantCulture));
        }
        return string.Join(' ', trace);
    }

    private static void CheckWiringAndReset()
    {
        var scheduler = new EventScheduler();
        var pins = new List<bool>();
        var cia = new Mos652x(scheduler, static _ => { }, pins.Add);
        cia.SetDayOfTimeRate(1000);
        cia.Write(1, 0);
        cia.Write(3, 0x10);
        cia.Write(1, 0x10);
        if (!pins.SequenceEqual([true, false, true]))
            throw new InvalidOperationException("CIA1 PB4 light pen wiring.");

        cia.Write(4, 0x34);
        cia.Write(5, 0x12);
        var marker = new ScheduledEvent(static () => { });
        scheduler.Schedule(marker, 3, Phase.Phi2);
        while (scheduler.IsPending(marker))
            scheduler.Clock();
        cia.Write(4, 0x56);
        if (cia.LastTimerA != 0x1234)
            throw new InvalidOperationException("CIA1 last Timer A value.");
        cia.Write(14, 1);
        cia.Reset();
        if (cia.LastTimerA != 0 || cia.Read(14) != 0 || cia.Read(4) != 0xff || cia.Read(11) != 1)
            throw new InvalidOperationException("CIA reset state.");
    }

    private static string[] Query(string oracle)
    {
        var info = new ProcessStartInfo(Path.GetFullPath(oracle))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(info) ?? throw new IOException("Cannot start CIA oracle.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        foreach (var item in Cases)
            process.StandardInput.WriteLine(item.Commands);
        process.StandardInput.Close();
        process.WaitForExit();
        string[] rows = output.GetAwaiter().GetResult().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (process.ExitCode != 0 || rows.Length != Cases.Length)
            throw new IOException($"CIA oracle returned {rows.Length} traces, exit code {process.ExitCode}.");
        return rows;
    }
}
