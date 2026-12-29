// SPDX-License-Identifier: GPL-2.0-or-later
// C# port of libsidplayfp 3.3.0 romCheck.h and player.cpp, 2026-12-29.
// Copyright 2012-2013 Leandro Nini <drfiemost@users.sourceforge.net>
using System.Security.Cryptography;

namespace SidPlayFp;

public sealed partial class SidInfo
{
    private enum Rom { Kernal, Basic, Chargen }

    internal void UpdateRoms(PlaybackOptions options)
    {
        KernalDescription = Identify(Rom.Kernal, options.KernalRom.Span);
        BasicDescription = Identify(Rom.Basic, options.BasicRom.Span);
        ChargenDescription = Identify(Rom.Chargen, options.CharacterRom.Span);
    }

    private static string Identify(Rom kind, ReadOnlySpan<byte> image)
    {
        if (image.IsEmpty) return string.Empty;

        // The upstream catalog uses MD5 for identification only. Keep the
        // catalogs separate even when two ROM types have the same size.
        string key = Convert.ToHexStringLower(MD5.HashData(image));
        return (kind, key) switch
        {
            (Rom.Kernal, "1ae0ea224f2b291dafa2c20b990bb7d4") => "C64 KERNAL first revision",
            (Rom.Kernal, "7360b296d64e18b88f6cf52289fd99a1") => "C64 KERNAL second revision",
            (Rom.Kernal, "479553fd53346ec84054f0b1c6237397") => "C64 KERNAL second revision (Japanese)",
            (Rom.Kernal, "39065497630802346bce17963f13c092") => "C64 KERNAL third revision",
            (Rom.Kernal, "27e26dbb267c8ebf1cd47105a6ca71e7") => "C64 KERNAL third revision (Swedish)",
            // romCheck.h repeats this key for Swedish C2G007. std::map::insert keeps the first entry.
            (Rom.Kernal, "e4aa56240fe13d8ad8d7d1dc8fec2395") => "C64 KERNAL third revision (Danish)",
            (Rom.Kernal, "174546cf655e874546af4eac5f5bf61b") => "C64 KERNAL third revision (Turkish)",
            (Rom.Kernal, "187b8c713b51931e070872bd390b472a") => "Commodore SX-64 KERNAL",
            (Rom.Kernal, "b7b1a42e11ff8efab4e49afc4faedeee") => "Commodore SX-64 KERNAL (Swedish)",
            (Rom.Kernal, "3abc938cac3d622e1a7041c15b928707") => "Cockroach Turbo-ROM",
            (Rom.Kernal, "631ea2ca0dcda414a90aeefeaf77fe45") => "Cockroach Turbo-ROM (SX-64)",
            (Rom.Kernal, "a9de1832e9be1a8c60f4f979df585681") => "Datel DOS-ROM 1.2",
            (Rom.Kernal, "da43563f218b46ece925f221ef1f4bc2") => "Datel Mercury 3 (NTSC)",
            (Rom.Kernal, "b7dc8ed82170c81773d4f5dc8069a000") => "Datel Turbo ROM II (PAL)",
            (Rom.Kernal, "6b309c76473dcf555c52c598c6a51011") => "Dolphin DOS v1.0",
            (Rom.Kernal, "c3c93b9a46f116acbfe7ee147c338c60") => "Dolphin DOS v2.0-1 AU",
            (Rom.Kernal, "2a441f4abd272d50f94b43c7ff3cc629") => "Dolphin DOS v2.0-1",
            (Rom.Kernal, "c7a175217e67dcb425feca5fcf2a01cc") => "Dolphin DOS v2.0-2",
            (Rom.Kernal, "7a9b1040cfbe769525bb9cdc28427be6") => "Dolphin DOS v2.0-3",
            (Rom.Kernal, "fc8fb5ec89b34ae41c8dc20907447e06") => "Dolphin DOS v3.0",
            (Rom.Kernal, "9a6e1c4b99c6f65323aa96940c7eb7f7") => "ExOS v3 fertig",
            (Rom.Kernal, "3241a4fcf2ba28ba3fc79826bc023814") => "ExOS v3",
            (Rom.Kernal, "cffd2616312801da56bcc6728f0e39ca") => "ExOS v4",
            (Rom.Kernal, "e6e2bb24a0fa414182b0fd149bde689d") => "TurboAccess",
            (Rom.Kernal, "c5c5990f0826fcbd372901e761fab1b7") => "TurboTrans v3.0-1",
            (Rom.Kernal, "042ffc11383849bdf0e600474cefaaaf") => "TurboTrans v3.0-2",
            (Rom.Kernal, "9d62852013fc2c29c3111c765698664b") => "Turbo-Process US",
            (Rom.Kernal, "f9c9838e8d6752dc6066a8c9e6c2e880") => "Turbo-Process",
            (Rom.Basic, "57af4ae21d4b705c2991d98ed5c1f7b8") => "C64 BASIC V2",
            (Rom.Chargen, "12a4202f5331d45af846af6c58fba946") => "C64 character generator",
            (Rom.Chargen, "cf32a93c0a693ed359a4f483ef6db53d") => "C64 character generator (Japanese)",
            (Rom.Chargen, "7a1906cd3993ad17a0a0b2b68da9c114") => "C64 character generator (Swedish)",
            (Rom.Chargen, "5973267e85b7b2b574e780874843180b") => "C64 character generator (Swedish C2G007)",
            (Rom.Chargen, "81a1a8e6e334caeadd1b8468bb7728d3") => "C64 character generator (Spanish)",
            (Rom.Chargen, "b3ad62b41b5f919fc56c3a40e636ec29") => "C64 character generator (Danish)",
            (Rom.Chargen, "7d82b1f8f750665b5879c16b03c617d9") => "C64 character generator (Turkish)",
            _ => "Unknown Rom"
        };
    }
}
