// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;
using SidPlayFp;

namespace Checks;

// Complete, synthetic SID files. Init and interrupt code are original hardware probes.
// No songs, ROMs or snapshots from a music collection are embedded in the suite.
internal static class PlayerFiles
{
    internal static byte[] Make(int version, bool rsid = false, ushort flags = 0x14,
        int chips = 1, ushort load = 0x1000, byte page = 0, bool nmi = false, bool fm = false)
    {
        int header = version == 1 ? 118 : 124;
        byte[] file = new byte[header + 2 + 0x300];
        (rsid ? "RSID"u8 : "PSID"u8).CopyTo(file);
        void Word(int p, int value) => BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(p), (ushort)value);
        Word(4, version);
        Word(6, header);
        Word(10, load);
        if (!rsid) Word(12, load + 0x200);
        Word(14, 3);
        Word(16, 1);
        if (!rsid) file[21] = 2;  // subtune 2 uses CIA1
        "C64 bus probe"u8.CopyTo(file.AsSpan(22));
        if (version > 1)
        {
            Word(118, flags);
            file[120] = page;
            file[121] = (byte)(page == 0 ? 0 : 1);
            file[122] = version == 5 ? (byte)chips : (byte)(chips > 1 ? 0x42 : 0);
            file[123] = (byte)(version == 4 && chips > 2 ? 0xe0 : 0);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(header), load);
        int start = header + 2;
        int pc = start;
        void Emit(params ReadOnlySpan<byte> bytes)
        {
            bytes.CopyTo(file.AsSpan(pc));
            pc += bytes.Length;
        }
        void Store(int addr) => Emit(0x8d, (byte)addr, (byte)(addr >> 8));
        void Set(int addr, int value) { Emit(0xa9, (byte)value); Store(addr); }
        void Load(int addr) => Emit(0xad, (byte)addr, (byte)(addr >> 8));

        Emit(0x78, 0x85, 0xf0, 0x86, 0xf1, 0x84, 0xf2); // SEI, remember A/X/Y
        Set(0xd011, 0x1b);
        Set(0xd001, 0x44);
        Set(0xd015, 1);         // sprite DMA
        Set(0xd017, 1);
        Set(0xd800, 0x7d);      // color RAM
        Set(0xdc14, 0x25);      // mirrored timer registers
        Set(0xdc15, 0x28);
        Set(0xdc03, 0x10);
        Set(0xdc01, 0);
        Set(0xdc01, 0x10);      // light pen
        if (rsid)
        {
            Set(0x314, 0);
            Set(0x315, (load >> 8) + 2);
            Set(0xdc0d, 0x81);
            Set(0xdc0e, 0x11);
        }
        if (nmi)
        {
            Set(0x318, 0xc0);
            Set(0x319, (load >> 8) + 2);
            Set(0xdd04, 0x35);
            Set(0xdd05, 0x12);
            Set(0xdd0d, 0x81);
            Set(0xdd0e, 0x11);
        }
        int Chip(int k) => version == 4 && k == 2 ? 0xde00 : 0xd400 + k * 32;
        for (int k = 0; k < chips; ++k)
        {
            int b = Chip(k);
            Set(b + 0x18, 0x1f);
            Set(b + 0x15, 0x04);
            Set(b + 0x16, 0x72);
            Set(b + 0x17, 0x91);
            Emit(0xa5, 0xf0, 0x45, 0xf1, 0x45, 0xf2); Store(b);
            Set(b + 1, 0x15 + k * 7);
            Set(b + 5, 0x04);
            Set(b + 6, 0xa2);
            Set(b + 4, 0x21);
            Set(b + 15, 0x39);
            Set(b + 18, 0x81);
        }
        if (fm)
        {
            // Sound Expander. Alternate base and mirrored address and data ports.
            void Register(int reg, int value)
            {
                int mirror = (reg & 1) << 7;
                Set(0xdf40 + mirror, reg);
                Set(0xdf50 + mirror, value);
            }
            Register(1, 0x20);
            Register(0x20, 0xc3);
            Register(0x23, 0x62);
            Register(0x40, 0x18);
            Register(0x43, 0x04);
            Register(0x60, 0xe7);
            Register(0x63, 0xf3);
            Register(0x80, 0x83);
            Register(0x83, 0x44);
            Register(0xe0, 1);
            Register(0xe3, 3);
            Register(0xc0, 0x0c);
            Register(0xa0, 0x71);
            Register(0xb0, 0x31);
            Set(0xdfc0, 0xa0);
            Load(0xdf60);
            Store(0xd402);
        }
        if (rsid) Emit(0x58);
        Emit(0x60);
        if (pc > start + 0x200) throw new InvalidOperationException("Probe init is too long.");

        pc = start + 0x200;
        Emit(0xe6, 0xf3);
        foreach (int source in new[] { 0xdc04, 0xd012, 0xd41b, 0xd013, 0xd800, 0x02a6, 0x8002, 0xde20 })
        {
            Load(source);
            Emit(0x45, 0xf3, 0x85, 0xf3);
        }
        for (int k = 0; k < chips; k++)
        {
            Emit(0x49, (byte)(0x33 + k));
            Store(Chip(k));
            Store(Chip(k) + 0x16);
        }
        if (fm)
        {
            Set(0xdf40, 0xa0);
            Load(0xdfe0);
            Emit(0x45, 0xf3);
            Store(0xdfd0);
            Load(0xdf60);
            Store(0xd403);
        }
        if (rsid) Emit(0x4c, 0x7e, 0xea); // KERNAL IRQ return
        else Emit(0x60);

        pc = start + 0x2c0;
        Emit(0x48); Load(0xdd0d); Load(0xd012); Store(0xd401); Emit(0x68, 0x40);
        return file;
    }
}
