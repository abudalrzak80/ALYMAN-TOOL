using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Alyman.Core.Link;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>What became of handing the extension to Claude's app.</summary>
public enum ClaudeGiven { Given, NoApp, Failed }

/// <summary>Finds Claude's app on this PC and hands it the extension file (see <see cref="ClaudeExe"/>).</summary>
public static class ClaudeApp
{
    /// <summary>The shortcut in the link's folder that does the same with a double click.</summary>
    public const string ShortcutName = "Install in Claude.lnk";

    private const string Packages = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    /// <summary>What starts the app, or null when it is not installed for this user.</summary>
    public static string? Find() =>
        ClaudeExe.Candidates(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), PackageFolders(), Running()).FirstOrDefault(File.Exists);

    /// <summary>
    /// Starts the app with the file, as the app itself wants it. An app that is closed is opened first: it looks at a
    /// file only once it is up. Everything starts through Explorer, so Claude never gets ALYMAN's administrator rights.
    /// </summary>
    public static async Task<ClaudeGiven> GiveAsync(string file, CancellationToken ct)
    {
        if (Find() is not { } exe) return ClaudeGiven.NoApp;
        string lnk = Path.Combine(Path.GetDirectoryName(file)!, ShortcutName);
        if (!Running().Any(ClaudeExe.IsApp))
        {
            if (!Save(lnk, exe, string.Empty)) return ClaudeGiven.Failed;
            Open(lnk);
            for (int i = 0; i < 40 && !HasWindow(); i++) await Task.Delay(500, ct).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        }
        if (!Save(lnk, exe, "\"" + file + "\"")) return ClaudeGiven.Failed;
        Open(lnk);
        return ClaudeGiven.Given;
    }

    private static void Open(string lnk)
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer) { ArgumentList = { lnk }, UseShellExecute = false })?.Dispose();
    }

    /// <summary>Writes the shortcut; false (and a line in the log) when Windows does not let it.</summary>
    internal static bool Save(string lnk, string exe, string arguments)
    {
        try
        {
            if (Type.GetTypeFromProgID("WScript.Shell") is not { } type) return false;
            dynamic ws = Activator.CreateInstance(type)!;
            try
            {
                dynamic sc = ws.CreateShortcut(lnk);
                sc.TargetPath = exe;
                sc.Arguments = arguments;
                sc.Description = "ALYMAN TOOL → Claude";
                sc.Save();
                return true;
            }
            finally { Marshal.FinalReleaseComObject(ws); }
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or InvalidCastException
                                      or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentException)
        {
            AppLog.Warn("اختصار Claude: " + e.Message);
            return false;
        }
    }

    private static List<string> PackageFolders()
    {
        var found = new List<string>();
        try
        {
            using var all = Registry.CurrentUser.OpenSubKey(Packages);
            foreach (string name in all?.GetSubKeyNames() ?? [])
            {
                if (!name.StartsWith("Claude_", StringComparison.OrdinalIgnoreCase)) continue;
                using var one = all!.OpenSubKey(name);
                if (one?.GetValue("PackageRootFolder") is string { Length: > 0 } folder) found.Add(folder);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return found;
    }

    private static List<string> Running()
    {
        var found = new List<string>();
        foreach (var p in Process.GetProcessesByName("claude"))
        {
            using (p)
            {
                try { if (p.MainModule?.FileName is { } path) found.Add(path); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }      // just ended, or not ours to look at
            }
        }
        return found;
    }

    private static bool HasWindow()
    {
        bool found = false;
        foreach (var p in Process.GetProcessesByName("claude"))
        {
            using (p)
            {
                try { found |= p.MainWindowHandle != IntPtr.Zero && ClaudeExe.IsApp(p.MainModule?.FileName); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
            }
        }
        return found;
    }
}
