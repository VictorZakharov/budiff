using System.Text.RegularExpressions;

namespace Budiff;

// Where reading a TypeScript file starts: past the header comments and the
// block of imports (and re-exports) at its top, on the first line after them
// that is not blank. A file opened fresh scrolls there instead of showing a
// screen of imports.
public static partial class ImportPreamble
{
    // A statement longer than this is not an import (a stray "import" that
    // never closes would otherwise swallow the file).
    private const int MaxStatementLines = 200;

    private static readonly string[] Extensions = [".ts", ".tsx", ".mts", ".cts"];

    public static bool AppliesTo(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return Array.Exists(Extensions, e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase));
    }

    // 0-based index of the first useful line; 0 when there are no imports to
    // skip (or nothing follows them).
    public static int FirstUsefulLine(IReadOnlyList<string?> lines)
    {
        var lastImport = LastImportLine(lines);
        if (lastImport < 0)
        {
            return 0;
        }

        for (var i = lastImport + 1; i < lines.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(lines[i]))
            {
                return i;
            }
        }

        return 0;
    }

    // Where the last import (or re-export) of the opening block ends; -1 when
    // the file does not open with one.
    private static int LastImportLine(IReadOnlyList<string?> lines)
    {
        var lastImport = -1;
        var inComment = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = (lines[i] ?? string.Empty).Trim();
            if (SkipsLine(line, ref inComment))
            {
                continue;
            }

            if (ImportEnd(lines, i, line) is not { } end)
            {
                break;
            }

            lastImport = end;
            i = end;
        }

        return lastImport;
    }

    // Lines that may stand between imports: blanks, comments, and directives
    // ('use strict'; "use client").
    private static bool SkipsLine(string line, ref bool inComment)
    {
        if (inComment)
        {
            inComment = !line.Contains("*/", StringComparison.Ordinal);
            return true;
        }

        if (line.StartsWith("/*", StringComparison.Ordinal))
        {
            inComment = line.IndexOf("*/", 2, StringComparison.Ordinal) < 0;
            return true;
        }

        return line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal) || line[0] is '\'' or '"';
    }

    // The last line of the import or re-export starting at line start (first
    // is that line, trimmed); null when another statement starts there.
    private static int? ImportEnd(IReadOnlyList<string?> lines, int start, string first)
    {
        var isImport = IsImportStart(first);
        if (!isImport && !IsReExportStart(first))
        {
            return null;
        }

        // The whole statement: an import may span lines ("import {" ... "} from './x'").
        var end = start;
        while (!Ends(lines[end] ?? string.Empty) && end + 1 < lines.Count && end - start < MaxStatementLines)
        {
            end++;
        }

        // "export {" is a re-export only when it names a module.
        return isImport || FromModule().IsMatch(Join(lines, start, end)) ? end : null;
    }

    private static bool IsImportStart(string line)
        => line.StartsWith("import", StringComparison.Ordinal)
           && (line.Length == 6 || line[6] is ' ' or '{' or '*' or '\'' or '"' or '\t');

    private static bool IsReExportStart(string line)
        => ExportList().IsMatch(line);

    private static bool Ends(string line)
    {
        var trimmed = line.TrimEnd();
        return trimmed.EndsWith(';')
               || FromModule().IsMatch(trimmed)
               || SideEffectImport().IsMatch(trimmed)
               || trimmed.Contains("require(", StringComparison.Ordinal);
    }

    private static string Join(IReadOnlyList<string?> lines, int from, int to)
    {
        var parts = new string?[to - from + 1];
        for (var i = from; i <= to; i++)
        {
            parts[i - from] = lines[i];
        }

        return string.Join("\n", parts);
    }

    [GeneratedRegex(@"\bfrom\s*['""]")]
    private static partial Regex FromModule();

    [GeneratedRegex(@"^\s*import\s*['""]")]
    private static partial Regex SideEffectImport();

    // export { a } / export * / export type { a } - the ones that can re-export.
    [GeneratedRegex(@"^export\s+(type\s+)?(\{|\*)")]
    private static partial Regex ExportList();
}
