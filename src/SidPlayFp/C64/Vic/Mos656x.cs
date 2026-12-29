// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright 2011-2021 Leandro Nini <drfiemost@users.sourceforge.net>
// Copyright 2009-2014 VICE Project
// Copyright 2007-2010 Antti Lankila
// Copyright 2001 Simon White
// 2026-12-29: C# port of libsidplayfp 3.3.0, src/c64/VIC_II/mos656x.h,
// mos656x.cpp and src/c64/c64vic.h.

namespace SidPlayFp.C64;

internal enum VicModel { Mos6567R56A, Mos6567R8, Mos6569, Mos6572, Mos6573 }

/// <summary>VIC-II register, IRQ and bus timing model used by the SID player.</summary>
internal sealed class Mos656x
{
    private const int RasterIrq = 1, LightpenIrq = 8;
    private const int FirstDmaLine = 0x30, LastDmaLine = 0xf7;
    private const int FetchCycle = 11, TextColumns = 40;
    private readonly EventScheduler scheduler;
    private readonly Action<bool> interrupt, setBa;
    private readonly ScheduledEvent raster, badLineChange, rasterEdge, penTrigger;
    private readonly byte[] registers = new byte[64];
    private readonly Lightpen pen = new();
    private readonly Sprites sprites;
    private long rasterClock;
    private int cyclesPerLine, maxRasters, lineCycle, rasterY, yScroll;
    private int irqFlags, irqMask;
    private bool badLinesEnabled, isBadLine, rasterMatched, vblanking, penAsserted;

    internal Mos656x(EventScheduler scheduler, Action<bool> interrupt, Action<bool> setBa)
    {
        this.scheduler = scheduler;
        this.interrupt = interrupt;
        this.setBa = setBa;
        sprites = new Sprites(registers);
        raster = new ScheduledEvent(RasterEvent);
        badLineChange = new ScheduledEvent(() => setBa(!isBadLine));
        rasterEdge = new ScheduledEvent(DetectRasterEdge);
        penTrigger = new ScheduledEvent(LatchLightpen);
        SetModel(VicModel.Mos6569);
    }

    internal void SetModel(VicModel model)
    {
        (maxRasters, cyclesPerLine) = model switch
        {
            VicModel.Mos6567R56A => (262, 64), // Old NTSC
            VicModel.Mos6567R8 => (263, 65),   // NTSC-M
            VicModel.Mos6569 => (312, 63),     // PAL-B
            VicModel.Mos6572 => (312, 65),     // PAL-N
            VicModel.Mos6573 => (263, 65),     // PAL-M
            _ => throw new ArgumentOutOfRangeException(nameof(model))
        };
        pen.SetScreenSize(maxRasters, cyclesPerLine);
        Reset();
    }

    internal void Reset()
    {
        irqFlags = irqMask = yScroll = lineCycle = 0;
        rasterY = maxRasters - 1;
        rasterClock = 0;
        badLinesEnabled = isBadLine = rasterMatched = vblanking = penAsserted = false;
        Array.Clear(registers);
        pen.Reset();
        sprites.Reset();
        scheduler.Cancel(raster);
        scheduler.Cancel(badLineChange);
        scheduler.Cancel(rasterEdge);
        scheduler.Cancel(penTrigger);
        scheduler.Schedule(raster, 0, Phase.Phi1);
    }

    internal byte Read(byte addr)
    {
        addr &= 0x3f;
        Sync();
        return addr switch
        {
            0x11 => (byte)((registers[addr] & 0x7f) | ((rasterY & 0x100) >> 1)),
            0x12 => (byte)(rasterY & 0xff),
            0x13 => pen.X,
            0x14 => pen.Y,
            0x19 => (byte)(irqFlags | 0x70),
            0x1a => (byte)(irqMask | 0xf0),
            < 0x20 => registers[addr],
            < 0x2f => (byte)(registers[addr] | 0xf0),
            _ => 0xff
        };
    }

    internal void Write(byte addr, byte data)
    {
        addr &= 0x3f;
        // The new register value is visible to actions at this raster position.
        registers[addr] = data;
        Sync();
        switch (addr)
        {
            case 0x11:
                WriteControl(data);
                goto case 0x12;
            case 0x12:
                if (!scheduler.IsPending(rasterEdge))
                    scheduler.Schedule(rasterEdge, 0, Phase.Phi1);
                break;
            case 0x17:
                sprites.LineCrunch(data, lineCycle);
                break;
            case 0x19:
                irqFlags &= (~data & 0x0f) | 0x80;
                HandleIrqState();
                break;
            case 0x1a:
                irqMask = data & 0x0f;
                HandleIrqState();
                break;
        }
    }

    private bool DisplayEnabled => (registers[0x11] & 0x10) != 0;

    private void WriteControl(byte data)
    {
        int oldScroll = yScroll;
        yScroll = data & 7;
        bool wasEnabled = badLinesEnabled;
        if (rasterY == FirstDmaLine && lineCycle == 0)
            badLinesEnabled = DisplayEnabled;
        if (rasterY == FirstDmaLine + 1 && DisplayEnabled)
            badLinesEnabled = true;

        if (rasterY is < FirstDmaLine or > LastDmaLine) return;
        bool wasBad = wasEnabled && oldScroll == (rasterY & 7);
        bool nowBad = badLinesEnabled && yScroll == (rasterY & 7);
        if (wasBad == nowBad) return;

        // Y-scroll writes can cancel a fetch before it starts or request one
        // late, up to the cycle preceding the internal row counter update.
        bool previous = isBadLine;
        if (wasBad)
        {
            if (lineCycle < FetchCycle) isBadLine = false;
        }
        else if (lineCycle <= FetchCycle + TextColumns + 6)
            isBadLine = true;
        if (previous != isBadLine && !scheduler.IsPending(badLineChange))
            scheduler.Schedule(badLineChange, 0, Phase.Phi1);
    }

    internal void Lightpen(bool asserted)
    {
        if (asserted) TriggerLightpen();
        else ClearLightpen();
    }

    internal void TriggerLightpen()
    {
        penAsserted = true;
        if (!scheduler.IsPending(penTrigger))
            scheduler.Schedule(penTrigger, 1);
    }

    internal void ClearLightpen() => penAsserted = false;

    private void LatchLightpen()
    {
        Sync();
        if (pen.Trigger(lineCycle, rasterY))
            ActivateIrq(LightpenIrq);
    }

    private void DetectRasterEdge()
    {
        bool previous = rasterMatched;
        rasterMatched = rasterY == registers[0x12] + ((registers[0x11] & 0x80) << 1);
        if (!previous && rasterMatched)
            ActivateIrq(RasterIrq);
    }

    private void ActivateIrq(int flag)
    {
        irqFlags |= flag;
        HandleIrqState();
    }

    private void HandleIrqState()
    {
        bool active = (irqFlags & irqMask & 0x0f) != 0;
        if (active == ((irqFlags & 0x80) != 0)) return;
        interrupt(active);
        irqFlags = active ? irqFlags | 0x80 : irqFlags & 0x7f;
    }

    private void CheckVblank()
    {
        if (rasterY == maxRasters - 1)
            vblanking = true;
        if (rasterY == FirstDmaLine && DisplayEnabled)
            badLinesEnabled = true;
        if (rasterY == LastDmaLine)
            badLinesEnabled = false;
        if (!vblanking)
        {
            rasterY++;
            DetectRasterEdge();
            if (rasterY == FirstDmaLine && !badLinesEnabled)
                badLinesEnabled = DisplayEnabled;
        }
        isBadLine = badLinesEnabled && rasterY is >= FirstDmaLine and <= LastDmaLine
            && (rasterY & 7) == yScroll;
    }

    private void Vblank()
    {
        if (!vblanking) return;
        vblanking = false;
        rasterY = 0;
        DetectRasterEdge();
        pen.Untrigger();
        if (penAsserted && pen.Retrigger())
            ActivateIrq(LightpenIrq);
    }

    private void Sync()
    {
        scheduler.Cancel(raster);
        RasterEvent();
    }

    private void RasterEvent()
    {
        long now = scheduler.GetTime(scheduler.Phase);
        long elapsed = now - rasterClock;
        int delay = 1;
        if (elapsed != 0)
        {
            rasterClock = now;
            lineCycle = (int)((lineCycle + elapsed) % cyclesPerLine);
            delay = ClockRaster();
        }
        scheduler.Schedule(raster, delay - (int)scheduler.Phase, Phase.Phi1);
    }

    private void StartDma(int index)
    {
        bool active = sprites.IsDma(1 << index);
        if (index == 0 || active)
            setBa(!active);
    }

    private void EndDma(int index)
    {
        if (index == 7 || !sprites.IsDma(6 << index))
            setBa(true);
    }

    // Return the distance to the next mandatory event. Register accesses
    // can interrupt a skipped span and resume on any cycle within it.
    private int ClockRaster()
    {
        if (lineCycle < FetchCycle)
            return ClockEarly();
        switch (lineCycle)
        {
            case FetchCycle:
                if (isBadLine) setBa(false);
                return 3;
            case 12:
            case 13:
                return 14 - lineCycle;
            case 14:
                sprites.UpdateMc();
                return 1;
            case 15:
                sprites.UpdateMcBase();
                return 39;
            case < 54:
                return 54 - lineCycle;
            default:
                return ClockLate();
        }
    }

    // The old 64-cycle NTSC chip shares the PAL-B schedule here.
    private int ClockEarly()
    {
        bool longLine = cyclesPerLine == 65;
        if (lineCycle == 0)
        {
            CheckVblank();
            if (longLine) StartDma(5);
            else EndDma(2);
            return 1;
        }
        if (lineCycle == 1)
        {
            Vblank();
            if (longLine) EndDma(3);
            else StartDma(5);
            return sprites.IsDma(longLine ? 0xf0 : 0xf8) ? 1 : 10;
        }
        switch (longLine ? lineCycle + 1 : lineCycle)
        {
            case 2: EndDma(3); break;
            case 3: StartDma(6); break;
            case 4: EndDma(4); break;
            case 5: StartDma(7); break;
            case 6:
                EndDma(5);
                return sprites.IsDma(0xc0) ? 2 : FetchCycle - lineCycle;
            case 8:
                EndDma(6);
                return 2;
            case 10:
                EndDma(7);
                return FetchCycle - lineCycle;
        }
        return 1;
    }

    // Sprite fetches start a cycle later on both NTSC revisions. The 64-cycle
    // chip checks display at cycle 57 and has no cycle 64.
    private int ClockLate()
    {
        bool pal = cyclesPerLine == 63;
        bool oldNtsc = cyclesPerLine == 64;
        switch (lineCycle)
        {
            case 54:
                if (pal)
                {
                    sprites.CheckDma(rasterY);
                    StartDma(0);
                }
                else setBa(true);
                break;
            case 55:
                sprites.CheckDma(rasterY);
                sprites.CheckExp();
                StartDma(0);
                break;
            case 56:
                if (pal) StartDma(1);
                else
                {
                    sprites.CheckDma(rasterY);
                    StartDma(0);
                }
                break;
            case 57:
                if (pal || oldNtsc) sprites.CheckDisplay();
                if (!pal) StartDma(1);
                if (pal) return sprites.IsDma(0x1f) ? 1 : 6;
                if (oldNtsc) return sprites.IsDma(0x1f) ? 2 : 7;
                break;
            case 58:
                if (pal) StartDma(2);
                else if (!oldNtsc)
                {
                    sprites.CheckDisplay();
                    return sprites.IsDma(0x1f) ? 1 : 7;
                }
                break;
            case 59:
                if (pal) EndDma(0);
                else StartDma(2);
                break;
            case 60:
                if (pal) StartDma(3);
                else EndDma(0);
                break;
            case 61:
                if (pal) EndDma(1);
                else StartDma(3);
                break;
            case 62:
                if (pal) StartDma(4);
                else EndDma(1);
                break;
            case 63: StartDma(4); break;
            case 64: EndDma(2); break;
        }
        return 1;
    }
}
