using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Budiff;
using Budiff.CodeAnalysis;
using Budiff.Git;

return BudiffCli.Run(args);

internal static class BudiffCli
{
    public static int Run(string[] args)
        => Run(args, Console.In, Console.Out, Console.Error, Console.IsInputRedirected);

    internal static int Run(string[] args, TextReader input, TextWriter output, TextWriter errorOutput, bool inputRedirected, string? workingDirectory = null)
    {
        AnsiConsole.TryEnableVirtualTerminal();
        var cwd = workingDirectory ?? Environment.CurrentDirectory;
        var options = CliOptions.Parse(args);
        if (options.ShowHelp)
        {
            AnsiRenderer.RenderHelp(output);
            return 0;
        }

        if (options.ShowVersion)
        {
            output.WriteLine("budiff " + McpServer.Version());
            return 0;
        }

        if (options.Error is { } error)
        {
            errorOutput.WriteLine(error);
            AnsiRenderer.RenderHelp(errorOutput);
            return 2;
        }

        if (ShouldReadStdin(options, input, inputRedirected))
        {
            return RenderStdinDiff(input.ReadToEnd(), output, errorOutput, options.Json);
        }

        if (options.Mcp)
        {
            return RunMcp(input, output, errorOutput, cwd);
        }

        if (options.OpenGui)
        {
            return AppLauncher.Launch(options, output);
        }

        // --json feeds machines; when stdout is a pipe hand them UTF-8 bytes
        // (matching the MCP server) instead of the OEM codepage. Interactive
        // terminal output keeps the console's own encoding.
        if (options.Json && ReferenceEquals(output, Console.Out) && Console.IsOutputRedirected)
        {
            using var utf8Json = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            return RenderTarget(options, cwd, utf8Json, errorOutput);
        }

        return RenderTarget(options, cwd, output, errorOutput);
    }

    private static int RunMcp(TextReader input, TextWriter output, TextWriter errorOutput, string cwd)
    {
        // MCP stdio must be UTF-8: clients spawn the server with redirected
        // pipes, which on Windows otherwise default to the OEM codepage and
        // mangle non-ASCII tool results. Wrap the raw streams (BOM-less)
        // instead of switching Console.OutputEncoding - no console codepage
        // side effect to restore. Only the real console streams are
        // rewrapped; tests inject in-memory readers/writers.
        if (ReferenceEquals(input, Console.In) && ReferenceEquals(output, Console.Out))
        {
            using var utf8Input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            using var utf8Output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            return new McpServer(utf8Input, utf8Output, errorOutput, cwd).Run();
        }

        return new McpServer(input, output, errorOutput, cwd).Run();
    }

    // The bird's-eye of the folder, or the diff of the one file asked for.
    private static int RenderTarget(CliOptions options, string cwd, TextWriter output, TextWriter errorOutput)
    {
        // --days 0 = all time; default window is 30 days.
        int? sinceDays = options.Days == 0 ? null : (options.Days ?? 30);

        GitRepositoryScope scope;
        try
        {
            scope = GitRepositoryReader.Open(cwd, options.GitRoot);
        }
        catch (Exception ex)
        {
            // The bird's-eye is a LOC analysis at heart; git only adds churn/commits/
            // authors. Outside a repository, fall back to the plain folder analysis.
            if (options.FilePath is null && !options.Json)
            {
                RenderPlainFolder(cwd, sinceDays, output);
                return 0;
            }

            errorOutput.WriteLine(ex.Message);
            return 1;
        }

        var target = new DiffTarget(options.BaseRef, options.HeadRef, options.HeadRef is null);
        if (options.FilePath is { } filePath)
        {
            return RenderFile(options, scope, target, ToRepoPath(scope.RepositoryRoot, filePath, cwd), output, errorOutput);
        }

        if (options.Json)
        {
            JsonRenderer.RenderList(GitRepositoryReader.ListChanges(scope, target), output);
        }
        else
        {
            RenderScope(scope, sinceDays, output);
        }

        return 0;
    }

    private static void RenderPlainFolder(string folder, int? sinceDays, TextWriter output)
        => AnsiRenderer.RenderAnalysis(
            CodeAnalysisRepositoryReader.Load(folder, sinceDays),
            output,
            new[] { $"folder: {folder}", "not a git repository - folder analysis only (no churn / commits / authors)" },
            sinceDays);

    private static void RenderScope(GitRepositoryScope scope, int? sinceDays, TextWriter output)
        => AnsiRenderer.RenderAnalysis(
            CodeAnalysisRepositoryReader.Load(scope.ScopeRoot, sinceDays),
            output,
            new[] { $"repo: {scope.RepositoryRoot}", $"scope: {(scope.ScopePrefix.Length == 0 ? "." : scope.ScopePrefix)}" },
            sinceDays);

    private static int RenderFile(CliOptions options, GitRepositoryScope scope, DiffTarget target, string repoPath, TextWriter output, TextWriter errorOutput)
    {
        var changeSet = GitRepositoryReader.ListChanges(scope, target);
        var file = changeSet.Files.FirstOrDefault(f =>
            f.Path.Equals(repoPath, StringComparison.OrdinalIgnoreCase)
            || f.Path.EndsWith("/" + repoPath, StringComparison.OrdinalIgnoreCase));

        if (file is null)
        {
            errorOutput.WriteLine($"No changed file matched '{options.FilePath}'.");
            return 1;
        }

        var diff = GitRepositoryReader.LoadDiff(scope, file, target);
        if (options.Json)
        {
            JsonRenderer.RenderDiff(changeSet, file, diff, output, options.ContextLines);
        }
        else
        {
            AnsiRenderer.RenderDiff(file, diff, output);
        }

        return 0;
    }

    private static bool ShouldReadStdin(CliOptions options, TextReader input, bool inputRedirected)
    {
        if (options.FilePath is not null || options.OpenGui || options.Mcp)
        {
            return false;
        }

        return options.Stdin || (inputRedirected && input.Peek() >= 0);
    }

    private static int RenderStdinDiff(string text, TextWriter output, TextWriter errorOutput, bool json)
    {
        if (json)
        {
            errorOutput.WriteLine("--json is not supported for stdin diffs.");
            return 2;
        }

        var files = UnifiedDiffParser.Parse(text);
        if (files.Count == 0)
        {
            errorOutput.WriteLine("No unified diff found on stdin.");
            return 1;
        }

        for (var i = 0; i < files.Count; i++)
        {
            if (i > 0)
            {
                output.WriteLine();
            }

            AnsiRenderer.RenderDiff(files[i].File, files[i].Diff, output);
        }

        return 0;
    }

    private static string ToRepoPath(string repositoryRoot, string path, string cwd)
    {
        var full = Path.GetFullPath(path, cwd);
        var rel = Path.GetRelativePath(repositoryRoot, full);
        return rel == "." ? string.Empty : rel.Replace('\\', '/');
    }
}
