using System.IO;
using System.Linq;
using Budiff;
using Xunit;

namespace Budiff.Cli.Tests;

public sealed class UnifiedDiffParserTests
{
    [Fact]
    public void Parse_ConvertsUnifiedHunkToSideBySideRows()
    {
        var files = UnifiedDiffParser.Parse(string.Join('\n', new[]
        {
            "diff --git a/src/App.cs b/src/App.cs",
            "index 1111111..2222222 100644",
            "--- a/src/App.cs",
            "+++ b/src/App.cs",
            "@@ -1,3 +1,4 @@",
            " line one",
            "-old value",
            "+new value",
            "+extra value",
            " line three",
        }));

        var file = Assert.Single(files);
        Assert.Equal("src/App.cs", file.File.Path);
        Assert.Equal(new DiffChurn(2, 1), file.File.Churn);
        Assert.Collection(
            file.Diff.Rows!,
            row => Assert.Equal(DiffKind.Unchanged, row.Kind),
            row =>
            {
                Assert.Equal(DiffKind.Modified, row.Kind);
                Assert.Equal("old value", row.OldText);
                Assert.Equal("new value", row.NewText);
            },
            row =>
            {
                Assert.Equal(DiffKind.Added, row.Kind);
                Assert.Equal("extra value", row.NewText);
            },
            row => Assert.Equal(DiffKind.Unchanged, row.Kind));
    }

    [Fact]
    public void Parse_DetectsAddedDeletedAndRenamedFiles()
    {
        var files = UnifiedDiffParser.Parse(string.Join('\n', new[]
        {
            "diff --git a/added.txt b/added.txt",
            "new file mode 100644",
            "--- /dev/null",
            "+++ b/added.txt",
            "@@ -0,0 +1 @@",
            "+added",
            "diff --git a/deleted.txt b/deleted.txt",
            "deleted file mode 100644",
            "--- a/deleted.txt",
            "+++ /dev/null",
            "@@ -1 +0,0 @@",
            "-deleted",
            "diff --git a/old.txt b/new.txt",
            "similarity index 80%",
            "rename from old.txt",
            "rename to new.txt",
            "--- a/old.txt",
            "+++ b/new.txt",
            "@@ -1 +1 @@",
            "-old",
            "+new",
        }));

        Assert.Equal(GitFileState.Added, files[0].File.State);
        Assert.Equal(GitFileState.Deleted, files[1].File.State);
        Assert.Equal(GitFileState.Renamed, files[2].File.State);
        Assert.Equal("old.txt", files[2].File.OldPath);
        Assert.Equal("new.txt", files[2].File.Path);
    }

    [Fact]
    public void Parse_KeepsBinaryAndMetadataOnlyFiles()
    {
        var files = UnifiedDiffParser.Parse(string.Join('\n', new[]
        {
            "diff --git a/logo.png b/logo.png",
            "Binary files a/logo.png and b/logo.png differ",
            "diff --git a/old.txt b/new.txt",
            "similarity index 100%",
            "rename from old.txt",
            "rename to new.txt",
        }));

        Assert.Equal(2, files.Count);
        Assert.True(files[0].File.IsBinary);
        Assert.Equal("Binary file not shown.", files[0].Diff.Placeholder);
        Assert.Equal(GitFileState.Renamed, files[1].File.State);
        Assert.Equal("No text changes in unified diff.", files[1].Diff.Placeholder);
    }

    // In a hunk, "--- x" is the removed line "-- x" (an SQL comment) and
    // "+++ x" the added line "++ x": the hunk's line counts tell them from a
    // file's header.
    [Theory]
    [InlineData("@@ -1,3 +1,2 @@", "--- old comment", DiffKind.Removed, "-- old comment")]
    [InlineData("@@ -1,2 +1,3 @@", "+++ counter;", DiffKind.Added, "++ counter;")]
    public void Parse_KeepsHunkLinesThatLookLikeFileHeaders(string hunk, string line, DiffKind kind, string text)
    {
        var file = Assert.Single(UnifiedDiffParser.Parse(string.Join('\n', new[]
        {
            "diff --git a/q.sql b/q.sql",
            "--- a/q.sql",
            "+++ b/q.sql",
            hunk,
            " select 1;",
            line,
            " select 2;",
        })));

        Assert.Equal("q.sql", file.File.Path);
        Assert.Equal(GitFileState.Modified, file.File.State);
        Assert.Equal(new[] { DiffKind.Unchanged, kind, DiffKind.Unchanged }, file.Diff.Rows!.Select(r => r.Kind));
        Assert.Equal(text, file.Diff.Rows![1].OldText ?? file.Diff.Rows![1].NewText);
    }

    [Fact]
    public void Parse_ReadsAFileHeaderRightAfterAFinishedHunk()
    {
        // A plain `diff -u` of two files has no "diff --git" line between
        // them: the second header must not become a changed line.
        var file = Assert.Single(UnifiedDiffParser.Parse(string.Join('\n', new[]
        {
            "--- a/one.sql",
            "+++ b/one.sql",
            "@@ -1 +1 @@",
            "--- old",
            "+-- new",
            "--- a/two.sql",
            "+++ b/two.sql",
            "@@ -1 +1 @@",
            "-before",
            "+after",
        })));

        Assert.Equal("two.sql", file.File.Path);
        Assert.Equal(new[] { "-- old", "before" }, file.Diff.Rows!.Select(r => r.OldText));
        Assert.Equal(new[] { "-- new", "after" }, file.Diff.Rows!.Select(r => r.NewText));
    }

    [Fact]
    public void Parse_KeepsAnUnchangedBlankLineWrittenWithoutItsSpace()
    {
        // git with diff.suppressBlankEmpty; a blank line after the hunk is not part of it.
        var file = Assert.Single(UnifiedDiffParser.Parse("--- a/x\n+++ b/x\n@@ -1,3 +1,3 @@\n one\n\n-two\n+three\n\n"));

        Assert.Equal(new[] { DiffKind.Unchanged, DiffKind.Unchanged, DiffKind.Modified }, file.Diff.Rows!.Select(r => r.Kind));
        Assert.Equal(3, file.Diff.Rows![2].OldNo);
    }

    [Fact]
    public void Run_RendersRedirectedUnifiedDiffWithoutRepositoryAccess()
    {
        var input = new StringReader(string.Join('\n', new[]
        {
            "diff --git a/file.txt b/file.txt",
            "--- a/file.txt",
            "+++ b/file.txt",
            "@@ -1 +1 @@",
            "-before",
            "+after",
        }));
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = BudiffCli.Run(Array.Empty<string>(), input, output, error, inputRedirected: true);

        Assert.Equal(0, exitCode);
        Assert.Contains("file.txt", output.ToString());
        Assert.Contains("before", output.ToString());
        Assert.Contains("after", output.ToString());
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public void Run_RejectsJsonForStdinDiffs()
    {
        var input = new StringReader(string.Join('\n', new[]
        {
            "diff --git a/file.txt b/file.txt",
            "--- a/file.txt",
            "+++ b/file.txt",
            "@@ -1 +1 @@",
            "-before",
            "+after",
        }));
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = BudiffCli.Run(new[] { "--json" }, input, output, error, inputRedirected: true);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, output.ToString());
        Assert.Contains("--json is not supported for stdin diffs.", error.ToString());
    }
}
