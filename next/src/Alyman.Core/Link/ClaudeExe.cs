namespace Alyman.Core.Link;

/// <summary>
/// Where Claude's Windows app is. Its package says nothing to Windows about extension files (.mcpb), so opening one
/// does nothing: the app itself must be started with it. Claude Code has a claude.exe too, and that one is not it.
/// </summary>
public static class ClaudeExe
{
    /// <summary>The command the app's package gives to Windows.</summary>
    public const string Alias = "claude-desktop.exe";

    /// <summary>Whether a program called claude.exe is the app with the window.</summary>
    public static bool IsApp(string? path) => path is not null
        && (path.Contains(@"\WindowsApps\Claude_", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\AnthropicClaude\", StringComparison.OrdinalIgnoreCase));

    /// <summary>What may be started, best first: the package's own command, the package, the older installer's copy.</summary>
    /// <param name="local">%LOCALAPPDATA%.</param>
    /// <param name="packages">Folders of the installed Claude packages.</param>
    /// <param name="running">Full paths of the claude.exe programs that run now.</param>
    public static IReadOnlyList<string> Candidates(string local, IEnumerable<string> packages, IEnumerable<string> running)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(running);
        return new[] { Join(local, "Microsoft", "WindowsApps", Alias) }
            .Concat(packages.Select(p => Join(p, "app", "claude.exe")).OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase))
            .Append(Join(local, "AnthropicClaude", "claude.exe"))
            .Concat(running.Where(IsApp))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string Join(params string[] parts) => string.Join('\\', parts.Select(p => p.TrimEnd('\\')));
}
