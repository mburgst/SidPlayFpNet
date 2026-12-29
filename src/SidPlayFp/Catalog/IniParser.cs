// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2010-2025 Leandro Nini
// 2026-12-29: C# port of libsidplayfp 3.3.0 src/utils/iniParser.h and .cpp.
// Distributed without warranty. See the accompanying GNU General Public License.

using System.Text;

namespace SidPlayFp;

/// <summary>Case-sensitive, first-value-wins INI syntax used by the HVSC database.</summary>
internal sealed class IniParser
{
    private readonly Dictionary<string, Dictionary<string, string>> sections = new(StringComparer.Ordinal);

    internal IniParser(string path)
    {
        // Read each source byte verbatim, as std::getline does. Only a comment
        // marker or section bracket at column zero has special meaning.
        using var input = new StreamReader(path, Encoding.Latin1, detectEncodingFromByteOrderMarks: false);
        Dictionary<string, string>? section = null;
        while (input.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] is ';' or '#')
                continue;
            if (line[0] == '[')
            {
                int end = line.IndexOf(']');
                if (end < 0)
                    continue;
                string name = line[1..end];
                if (!sections.TryGetValue(name, out section))
                {
                    section = new Dictionary<string, string>(StringComparer.Ordinal);
                    sections.Add(name, section);
                }
                continue;
            }
            if (section == null)
                continue;
            int equals = line.IndexOf('=');
            if (equals < 0)
                continue;
            // Only spaces immediately preceding '=' are stripped. With an
            // initial '=' the upstream reverse search starts at the line end.
            int endKey = equals == 0 ? line.Length : equals;
            string key = line.AsSpan(0, endKey).TrimEnd(' ').ToString();
            section.TryAdd(key, line[(equals + 1)..]);
        }
    }

    internal string? GetValue(string section, string key) =>
        sections.TryGetValue(section, out var values) ? values.GetValueOrDefault(key) : null;
}
