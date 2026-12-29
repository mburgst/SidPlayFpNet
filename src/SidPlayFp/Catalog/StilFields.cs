// SPDX-License-Identifier: GPL-2.0-or-later
// C# port, 2026-12-29, of libsidplayfp v3.3.0 src/utils/STILview/{stil.cpp,stil.h,stildefs.h}.
// Copyright 1998, 2002 by LaLa <LaLa@C64.org>
// Copyright 2012-2015 Leandro Nini <drfiemost@users.sourceforge.net>
// Distributed without warranty. See the accompanying GNU General Public License.

using System.Buffers;
using System.Globalization;

namespace SidPlayFp;

public sealed partial class Stil
{
    // Keep marker priority for the single-tune leading-comment case.
    private static readonly string[] Labels = ["   NAME: ", " AUTHOR: ", "  TITLE: ", " ARTIST: ", "COMMENT: "];
    private static readonly SearchValues<string> Fields = SearchValues.Create(Labels, StringComparison.Ordinal);

    private static string? GetField(string text, int tune, StilField field)
    {
        if (tune == 0 && field == StilField.All) return text;
        if (tune == 0 && field != StilField.Comment) return null;

        var body = text.AsSpan();
        int first = body.IndexOf("(#");
        if (first < 0 || (first > 0 && body[first - 1] != '\n'))
        {
            // A leading comment in a single-tune file belongs to the file.
            if (body.StartsWith("COMMENT: "))
            {
                int next = -1;
                foreach (string marker in Labels.AsSpan(0, 4))
                {
                    next = body.IndexOf(marker);
                    if (next >= 0) break;
                }
                if (tune == 0) return next < 0 ? text : text[..next];
                if (next < 0) return null;
                body = body[next..];
            }
            return tune == 1 ? GetOneField(body, field) : null;
        }

        if (tune == 0) return first == 0 ? null : GetOneField(body[..first], field);

        // Skip the requested (#n) line and stop before the next designation.
        string tag = "(#" + tune.ToString(CultureInfo.InvariantCulture) + ")";
        int start = body.IndexOf(tag);
        if (start < 0) return null;
        body = body[start..];
        body = body[(body.IndexOf('\n') + 1)..];
        int end = body.IndexOf("\n(#");
        return GetOneField(end < 0 ? body : body[..(end + 1)], field);
    }

    private static string? GetOneField(ReadOnlySpan<char> body, StilField field)
    {
        if (field == StilField.All) return body.ToString();
        if (field is < StilField.Name or > StilField.Comment) return null;
        int start = body.IndexOf(Labels[(int)field - 1]);
        if (start < 0) return null;
        var tail = body[start..];
        int next = tail[1..].IndexOfAny(Fields);
        return (next < 0 ? tail : tail[..(next + 1)]).ToString();
    }
}
