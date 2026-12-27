internal sealed record CliOptions(
    bool GitRoot,
    bool OpenGui,
    bool Mcp,
    bool Stdin,
    bool ShowHelp,
    bool ShowVersion,
    string BaseRef,
    string? HeadRef,
    string? FilePath,
    bool Json,
    int? Days,
    int? ContextLines,
    string? Error)
{
    private static readonly CliOptions Defaults = new(
        GitRoot: false,
        OpenGui: false,
        Mcp: false,
        Stdin: false,
        ShowHelp: false,
        ShowVersion: false,
        BaseRef: "HEAD",
        HeadRef: null,
        FilePath: null,
        Json: false,
        Days: null,
        ContextLines: null,
        Error: null);

    // Of several errors the last one is reported, and options that do not go
    // together come after every error in the arguments themselves.
    public static CliOptions Parse(string[] args)
    {
        var options = Defaults;
        for (var i = 0; i < args.Length; i++)
        {
            options = options.WithFlag(args[i])
                ?? options.WithValueOption(args, ref i)
                ?? options.WithPositional(args[i]);
        }

        return options with { Error = options.Conflict() ?? options.Error };
    }

    // An option that stands alone; null when arg is not one.
    private CliOptions? WithFlag(string arg)
    {
        switch (arg)
        {
            case "-h":
            case "--help":
                return this with { ShowHelp = true };
            case "--version":
                return this with { ShowVersion = true };
            case "-r":
            case "--repo":
            case "--gitroot":
                return this with { GitRoot = true };
            case "-i":
                return this with { OpenGui = true };
            case "--stdin":
                return this with { Stdin = true };
            case "--json":
                return this with { Json = true };
            default:
                return null;
        }
    }

    // An option followed by its value, which i moves on to; null when args[i]
    // is not one.
    private CliOptions? WithValueOption(string[] args, ref int i)
    {
        switch (args[i])
        {
            case "--base":
                return NextValue(args, ref i) is { } baseRef
                    ? this with { BaseRef = baseRef }
                    : this with { Error = "--base requires a ref." };
            case "--head":
                return NextValue(args, ref i) is { } headRef
                    ? this with { HeadRef = headRef }
                    : this with { Error = "--head requires a ref." };
            case "--days":
                return NextCount(args, ref i) is { } days
                    ? this with { Days = days }
                    : this with { Error = "--days requires a non-negative number (0 = all time)." };
            case "--context":
                return NextCount(args, ref i) is { } context
                    ? this with { ContextLines = context }
                    : this with { Error = "--context requires a non-negative number of unchanged lines to keep around changes." };
            default:
                return null;
        }
    }

    private static string? NextValue(string[] args, ref int i)
        => ++i < args.Length ? args[i] : null;

    private static int? NextCount(string[] args, ref int i)
        => int.TryParse(NextValue(args, ref i), out var count) && count >= 0 ? count : null;

    // `mcp`, or the file to show.
    private CliOptions WithPositional(string arg)
    {
        if (arg == "mcp")
        {
            return FilePath is null
                ? this with { Mcp = true }
                : this with { Error = "`mcp` must be the first positional argument." };
        }

        if (arg.StartsWith("-", StringComparison.Ordinal))
        {
            return this with { Error = $"Unknown option '{arg}'." };
        }

        return FilePath is null
            ? this with { FilePath = arg }
            : this with { Error = "Only one file path can be provided." };
    }

    // Why these options cannot be used together; null when they can.
    private string? Conflict()
    {
        if (ContextLines is not null && !Json)
        {
            return "--context requires --json.";
        }

        if (Stdin && FilePath is not null)
        {
            return "--stdin cannot be combined with a file path.";
        }

        return Mcp ? McpConflict() : OpenGui ? GuiConflict() : null;
    }

    private string? McpConflict()
    {
        if (FilePath is not null)
        {
            return "mcp cannot be combined with a file path.";
        }

        if (Stdin)
        {
            return "mcp cannot be combined with --stdin.";
        }

        if (Json)
        {
            return "mcp cannot be combined with --json.";
        }

        return OpenGui ? "mcp cannot be combined with -i." : null;
    }

    private string? GuiConflict()
    {
        if (Stdin)
        {
            return "--stdin cannot be combined with -i.";
        }

        return Json ? "--json cannot be combined with -i." : null;
    }
}
