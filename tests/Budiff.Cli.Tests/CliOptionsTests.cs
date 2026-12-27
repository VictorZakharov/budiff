using Xunit;

namespace Budiff.Cli.Tests;

public sealed class CliOptionsTests
{
    [Fact]
    public void Parse_ReadsEveryOption()
    {
        var none = CliOptions.Parse([]);
        Assert.Equal(new CliOptions(false, false, false, false, false, false, "HEAD", null, null, false, null, null, null), none);

        Assert.Equal(none with { ShowHelp = true }, CliOptions.Parse(["-h"]));
        Assert.Equal(none with { ShowHelp = true }, CliOptions.Parse(["--help"]));
        Assert.Equal(none with { ShowVersion = true }, CliOptions.Parse(["--version"]));
        Assert.Equal(none with { GitRoot = true }, CliOptions.Parse(["-r"]));
        Assert.Equal(none with { GitRoot = true }, CliOptions.Parse(["--repo"]));
        Assert.Equal(none with { GitRoot = true }, CliOptions.Parse(["--gitroot"]));
        Assert.Equal(none with { OpenGui = true }, CliOptions.Parse(["-i"]));
        Assert.Equal(none with { Stdin = true }, CliOptions.Parse(["--stdin"]));
        Assert.Equal(none with { Mcp = true }, CliOptions.Parse(["mcp"]));
        Assert.Equal(
            none with { BaseRef = "main", HeadRef = "topic", Days = 0, ContextLines = 5, Json = true, FilePath = "a.cs" },
            CliOptions.Parse(["--base", "main", "--head", "topic", "--days", "0", "--context", "5", "--json", "a.cs"]));

        // An option's value is taken as it is, whatever it looks like.
        Assert.Equal(none with { BaseRef = "--json" }, CliOptions.Parse(["--base", "--json"]));
    }

    [Theory]
    [InlineData("--base", "--base requires a ref.")]
    [InlineData("--head", "--head requires a ref.")]
    [InlineData("--days", "--days requires a non-negative number (0 = all time).")]
    [InlineData("--days x", "--days requires a non-negative number (0 = all time).")]
    [InlineData("--days -1", "--days requires a non-negative number (0 = all time).")]
    [InlineData("--context", "--context requires a non-negative number of unchanged lines to keep around changes.")]
    [InlineData("--context -1 --json", "--context requires a non-negative number of unchanged lines to keep around changes.")]
    [InlineData("--context 3", "--context requires --json.")]
    [InlineData("a.cs mcp", "`mcp` must be the first positional argument.")]
    [InlineData("-", "Unknown option '-'.")]
    [InlineData("-x -y", "Unknown option '-y'.")]
    [InlineData("-i --json", "--json cannot be combined with -i.")]
    [InlineData("-i --stdin", "--stdin cannot be combined with -i.")]
    [InlineData("-i --stdin --json", "--stdin cannot be combined with -i.")]
    [InlineData("mcp -i", "mcp cannot be combined with -i.")]
    [InlineData("mcp --json", "mcp cannot be combined with --json.")]
    [InlineData("mcp --stdin", "mcp cannot be combined with --stdin.")]
    [InlineData("mcp a.cs", "mcp cannot be combined with a file path.")]
    [InlineData("mcp a.cs --stdin -i --json", "--stdin cannot be combined with a file path.")]
    [InlineData("--stdin a.cs", "--stdin cannot be combined with a file path.")]
    [InlineData("--stdin a.cs --context 3", "--context requires --json.")]
    [InlineData("-x -i --json", "--json cannot be combined with -i.")]
    public void Parse_ReportsTheError(string args, string error)
        => Assert.Equal(error, CliOptions.Parse(args.Split(' ')).Error);
}
