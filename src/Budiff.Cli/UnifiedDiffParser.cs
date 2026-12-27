using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Budiff;
using Budiff.Git;

internal static partial class UnifiedDiffParser
{
    private static readonly Regex HunkHeaderPattern = BuildHunkHeaderPattern();

    public static IReadOnlyList<UnifiedDiffFile> Parse(string text)
    {
        var files = new List<UnifiedDiffFile>();
        FileBuilder? current = null;

        foreach (var line in SplitLines(text))
        {
            // Before any header: "--- x" can be the removed line "-- x".
            if (current?.TryAddHunkLine(line) == true)
            {
                continue;
            }

            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                AddCurrent();
                current = new FileBuilder(ParseDiffGitPath(line));
                continue;
            }

            // A plain `diff -u` has no "diff --git" line: its file starts here.
            if (line.StartsWith("--- ", StringComparison.Ordinal) || line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                current ??= new FileBuilder("stdin.diff");
            }

            current?.Read(line);
        }

        AddCurrent();
        return files;

        void AddCurrent()
        {
            if (current is null)
            {
                return;
            }

            var parsed = current.Build();
            if (parsed is not null)
            {
                files.Add(parsed);
            }
        }
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            yield return line;
        }
    }

    private static string ParseDiffGitPath(string line)
    {
        var rest = line["diff --git ".Length..].Trim();
        var newPathMarker = " b/";
        var markerIndex = rest.IndexOf(newPathMarker, StringComparison.Ordinal);
        if (markerIndex >= 0)
        {
            return NormalizeDiffPath(rest[(markerIndex + 1)..]);
        }

        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? NormalizeDiffPath(parts[^1]) : "stdin.diff";
    }

    private static string ParseFileMarker(string text)
    {
        var path = text.Trim();
        var tabIndex = path.IndexOf('\t');
        if (tabIndex >= 0)
        {
            path = path[..tabIndex];
        }

        return NormalizeDiffPath(path);
    }

    private static string NormalizeDiffPath(string path)
    {
        path = path.Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
        {
            path = path[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
        }

        if (path.Equals("/dev/null", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return path.StartsWith("a/", StringComparison.Ordinal) || path.StartsWith("b/", StringComparison.Ordinal)
            ? path[2..]
            : path;
    }

    [GeneratedRegex(@"^@@ -(?<old>\d+)(?:,(?<oldCount>\d+))? \+(?<new>\d+)(?:,(?<newCount>\d+))? @@", RegexOptions.CultureInvariant)]
    private static partial Regex BuildHunkHeaderPattern();

    private sealed class FileBuilder
    {
        private readonly List<DiffRow> _rows = new();
        private readonly List<PendingLine> _removed = new();
        private readonly List<PendingLine> _added = new();
        private int _oldLine;
        private int _newLine;
        // Lines the current hunk's header still promises.
        private int _oldLeft;
        private int _newLeft;
        private bool _hasMetadata;
        private bool _inHunk;
        private bool _isBinary;

        public FileBuilder(string path)
        {
            Path = path;
        }

        public string Path { get; private set; }

        public string? OldPath { get; private set; }

        public GitFileState State { get; private set; } = GitFileState.Modified;

        // One line of this file's part of the diff, after its "diff --git" line.
        public void Read(string line)
        {
            if (ReadPath(line) || ReadChangeType(line))
            {
                return;
            }

            if (line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                StartHunk(line);
            }
            else
            {
                AddHunkLine(line);
            }
        }

        private bool ReadPath(string line)
        {
            if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                SetOldPath(ParseFileMarker(line[4..]));
            }
            else if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                SetNewPath(ParseFileMarker(line[4..]));
            }
            else if (line.StartsWith("rename from ", StringComparison.Ordinal))
            {
                SetOldPath(NormalizeDiffPath(line["rename from ".Length..]));
                State = GitFileState.Renamed;
            }
            else if (line.StartsWith("rename to ", StringComparison.Ordinal))
            {
                SetNewPath(NormalizeDiffPath(line["rename to ".Length..]));
                State = GitFileState.Renamed;
            }
            else
            {
                return false;
            }

            return true;
        }

        private bool ReadChangeType(string line)
        {
            if (line.StartsWith("new file mode ", StringComparison.Ordinal))
            {
                State = GitFileState.Added;
            }
            else if (line.StartsWith("deleted file mode ", StringComparison.Ordinal))
            {
                State = GitFileState.Deleted;
            }
            else if (line.StartsWith("Binary files ", StringComparison.Ordinal))
            {
                MarkBinary();
            }
            else
            {
                return false;
            }

            return true;
        }

        private void SetOldPath(string path)
        {
            _hasMetadata = true;
            if (path.Length == 0)
            {
                State = GitFileState.Added;
                return;
            }

            OldPath = path;
            if (Path.Length == 0 || Path == "stdin.diff")
            {
                Path = path;
            }
        }

        private void SetNewPath(string path)
        {
            _hasMetadata = true;
            if (path.Length == 0)
            {
                State = GitFileState.Deleted;
                Path = OldPath ?? Path;
                return;
            }

            Path = path;
            if (OldPath is not null && !OldPath.Equals(Path, StringComparison.OrdinalIgnoreCase))
            {
                State = GitFileState.Renamed;
            }
        }

        private void MarkBinary()
        {
            _hasMetadata = true;
            _isBinary = true;
        }

        private void StartHunk(string header)
        {
            FlushPending();
            _oldLeft = 0;
            _newLeft = 0;

            var match = HunkHeaderPattern.Match(header);
            if (!match.Success)
            {
                _inHunk = false;
                return;
            }

            _oldLine = int.Parse(match.Groups["old"].Value);
            _newLine = int.Parse(match.Groups["new"].Value);
            _oldLeft = LineCount(match.Groups["oldCount"]);
            _newLeft = LineCount(match.Groups["newCount"]);
            _inHunk = true;

            // "@@ -1 +1 @@": a count left out is one line.
            static int LineCount(Group count) => count.Success ? int.Parse(count.Value) : 1;
        }

        // Adds a line the hunk's header still promises; false when the line is
        // not one, so it may be the next header.
        public bool TryAddHunkLine(string line)
        {
            // git can write an unchanged blank line without its leading space
            // (diff.suppressBlankEmpty).
            var marker = line.Length == 0 ? ' ' : line[0];
            var promised = marker switch
            {
                ' ' => _oldLeft > 0 && _newLeft > 0,
                '-' => _oldLeft > 0,
                '+' => _newLeft > 0,
                _ => false,
            };
            if (!promised)
            {
                return false;
            }

            _oldLeft -= marker == '+' ? 0 : 1;
            _newLeft -= marker == '-' ? 0 : 1;
            AddHunkLine(line.Length == 0 ? " " : line);
            return true;
        }

        private void AddHunkLine(string line)
        {
            if (!_inHunk || line.Length == 0)
            {
                return;
            }

            if (line[0] == '\\')
            {
                return;
            }

            var content = line.Length == 1 ? string.Empty : line[1..];
            switch (line[0])
            {
                case ' ':
                    FlushPending();
                    _rows.Add(new DiffRow(_oldLine++, content, _newLine++, content, DiffKind.Unchanged));
                    break;
                case '-':
                    _removed.Add(new PendingLine(_oldLine++, content));
                    break;
                case '+':
                    _added.Add(new PendingLine(_newLine++, content));
                    break;
            }
        }

        public UnifiedDiffFile? Build()
        {
            FlushPending();
            if (!_isBinary && _rows.Count == 0)
            {
                if (!_hasMetadata)
                {
                    return null;
                }

                var placeholderFile = BuildChangedFile(isBinary: false, new DiffChurn(0, 0));
                return new UnifiedDiffFile(placeholderFile, DiffResult.Message("No text changes in unified diff."));
            }

            var diff = _isBinary ? DiffResult.Message("Binary file not shown.") : DiffResult.FromRows(_rows);
            var churn = diff.Rows is { } rows ? DiffMetrics.Churn(rows) : new DiffChurn(0, 0);
            var file = BuildChangedFile(_isBinary, churn);
            return new UnifiedDiffFile(file, diff);
        }

        private ChangedFile BuildChangedFile(bool isBinary, DiffChurn churn)
        {
            var oldPath = OldPath is not null && !OldPath.Equals(Path, StringComparison.OrdinalIgnoreCase) ? OldPath : null;
            return new ChangedFile(Path, oldPath, Path, State, churn, AuthorCount: 0, CommitCount: 0, IsBinary: isBinary);
        }

        private void FlushPending()
        {
            var paired = Math.Min(_removed.Count, _added.Count);
            for (var i = 0; i < paired; i++)
            {
                _rows.Add(new DiffRow(_removed[i].LineNumber, _removed[i].Text, _added[i].LineNumber, _added[i].Text, DiffKind.Modified));
            }

            foreach (var line in _removed.Skip(paired))
            {
                _rows.Add(new DiffRow(line.LineNumber, line.Text, null, null, DiffKind.Removed));
            }

            foreach (var line in _added.Skip(paired))
            {
                _rows.Add(new DiffRow(null, null, line.LineNumber, line.Text, DiffKind.Added));
            }

            _removed.Clear();
            _added.Clear();
        }
    }

    private sealed record PendingLine(int LineNumber, string Text);
}

internal sealed record UnifiedDiffFile(ChangedFile File, DiffResult Diff);
