using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Alyman.Windows;

/// <summary>
/// The folder the window's browser (WebView2) keeps its files in. One browser at a time owns it: one that hangs there from
/// the last run, or damaged files, and the next window waits for a page that never comes. So leftovers are ended before a
/// page is opened, and a folder that does not work is left for a new one. Nothing in it is needed: the page keeps only
/// its colours and the last tab there.
/// </summary>
public sealed partial class PageFolder
{
    private const string First = "WebView2", Note = "WebView2.use", Browser = "msedgewebview2";
    private readonly string _root;

    /// <param name="root">%LOCALAPPDATA%\ALYMAN.</param>
    public PageFolder(string root) => _root = root;

    [GeneratedRegex(@"^WebView2-(\d{1,6})$", RegexOptions.CultureInvariant)]
    private static partial Regex Later();

    /// <summary>The folder in use.</summary>
    public string Current
    {
        get
        {
            try
            {
                string name = File.Exists(Path.Combine(_root, Note)) ? File.ReadAllText(Path.Combine(_root, Note)).Trim() : First;
                if (Later().IsMatch(name)) return Path.Combine(_root, name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return Path.Combine(_root, First);
        }
    }

    /// <summary>From now on a new, empty folder is used, also by the next start.</summary>
    public string Renew()
    {
        int n = Later().Match(Path.GetFileName(Current)) is { Success: true } m ? int.Parse(m.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture) : 1;
        string name;
        do name = First + "-" + (++n).ToString(System.Globalization.CultureInfo.InvariantCulture); while (Path.Exists(Path.Combine(_root, name)));
        try
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(Path.Combine(_root, Note), name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("مجلد الصفحة: " + e.Message); return Path.Combine(_root, name); }
        return Path.Combine(_root, name);
    }

    /// <summary>Deletes the folders that are not in use any more. What cannot be deleted now is tried again at the next start.</summary>
    public void DeleteOld()
    {
        string current = Path.GetFileName(Current);
        try
        {
            foreach (var d in Directory.EnumerateFileSystemEntries(_root, First + "*").ToList())
            {
                string name = Path.GetFileName(d);
                if (name.Equals(current, StringComparison.OrdinalIgnoreCase) || (name != First && !Later().IsMatch(name))) continue;
                try { if (Directory.Exists(d)) Directory.Delete(d, recursive: true); else File.Delete(d); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Waits until no browser uses the folder any more (that of a copy that just closed needs a second or two), then ends
    /// what is still there. Only for a program that has no page open itself. Returns how many processes had to be ended.
    /// </summary>
    public static async Task<int> FreeAsync(string folder, TimeSpan patience, CancellationToken ct, string browser = Browser)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var left = Leftovers(folder, browser);
            try
            {
                if (left.Count == 0) return 0;
                if (clock.Elapsed >= patience)
                {
                    int ended = 0;
                    foreach (var p in left)
                        try { p.Kill(); ended++; }
                        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }      // it has just ended by itself
                    for (int i = 0; i < 20 && left.Any(Runs); i++) await Task.Delay(100, ct).ConfigureAwait(false);      // its files are free only then
                    return ended;
                }
            }
            finally { foreach (var p in left) p.Dispose(); }
            await Task.Delay(150, ct).ConfigureAwait(false);
        }
    }

    private static bool Runs(Process p)
    {
        try { return !p.HasExited; } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>The browser processes that were started for this very folder: it stands in the command line of each.</summary>
    private static List<Process> Leftovers(string folder, string browser)
    {
        var found = new List<Process>();
        foreach (var p in Process.GetProcessesByName(browser))
        {
            if (CommandLine(p.Id).Contains(folder + "\\", StringComparison.OrdinalIgnoreCase)) found.Add(p);
            else p.Dispose();
        }
        return found;
    }

    /// <summary>The command line of a process, or nothing when Windows does not give it.</summary>
    internal static string CommandLine(int id)
    {
        const int QueryLimited = 0x1000, CommandLineInformation = 60, Size = 0x10000 + 32;
        IntPtr process = NativeMethods.OpenProcess(QueryLimited, false, id);
        if (process == IntPtr.Zero) return string.Empty;
        IntPtr buffer = Marshal.AllocHGlobal(Size);
        try
        {
            // a UNICODE_STRING, and its text behind it in the same buffer
            if (NativeMethods.NtQueryInformationProcess(process, CommandLineInformation, buffer, Size, out _) != 0) return string.Empty;
            int length = (ushort)Marshal.ReadInt16(buffer);
            IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return text == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(text, length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            _ = NativeMethods.CloseHandle(process);
        }
    }

    private static class NativeMethods
    {
#pragma warning disable SYSLIB1054 // plain calls; LibraryImport would need unsafe code for the whole project
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("ntdll.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int NtQueryInformationProcess(IntPtr process, int what, IntPtr buffer, int size, out int needed);
#pragma warning restore SYSLIB1054
    }
}
