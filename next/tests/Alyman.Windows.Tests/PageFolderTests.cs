using System.Diagnostics;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

public sealed class PageFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("alyman-page-").FullName;

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    [Fact]
    public void A_folder_that_does_not_work_is_left_for_a_new_one_and_deleted_later()
    {
        var f = new PageFolder(_root);
        Assert.Equal(Path.Combine(_root, "WebView2"), f.Current);
        Directory.CreateDirectory(Path.Combine(_root, "WebView2", "EBWebView"));
        Directory.CreateDirectory(Path.Combine(_root, "WebView2-2"));            // a name that is taken is passed over
        Assert.Equal(Path.Combine(_root, "WebView2-3"), f.Renew());
        Assert.Equal(Path.Combine(_root, "WebView2-3"), new PageFolder(_root).Current);
        Directory.CreateDirectory(f.Current);
        Directory.CreateDirectory(Path.Combine(_root, "WebView2 mine"));
        File.WriteAllText(Path.Combine(_root, "settings.txt"), "x");
        f.DeleteOld();
        Assert.Equal(["WebView2 mine", "WebView2-3", "WebView2.use", "settings.txt"], Directory.EnumerateFileSystemEntries(_root).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal));
        Assert.Equal(Path.Combine(_root, "WebView2-4"), f.Renew());
    }

    [Theory]
    [InlineData(@"..\..\Windows")]
    [InlineData(@"C:\Windows")]
    [InlineData("WebView2-")]
    [InlineData("WebView2-2\nx")]
    [InlineData("")]
    public void Only_its_own_names_are_taken_from_the_note(string note)
    {
        File.WriteAllText(Path.Combine(_root, "WebView2.use"), note);
        Assert.Equal(Path.Combine(_root, "WebView2"), new PageFolder(_root).Current);
    }

    [Fact]
    public async Task Only_a_browser_of_this_very_folder_is_ended()
    {
        if (!OperatingSystem.IsWindows()) return;
        Process Run(string folder) => Process.Start(new ProcessStartInfo("ping.exe", "-n 60 -w 1000 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder })!;
        // ping takes no folder: a copy of it that lies in the folder has the folder in its command line
        Process Copy(string folder)
        {
            Directory.CreateDirectory(folder);
            string exe = Path.Combine(folder, "alymanping.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe);
            return Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
        }
        string mine = Path.Combine(_root, "WebView2"), other = Path.Combine(_root, "WebView2-2");
        using var a = Copy(mine);
        using var b = Copy(other);
        using var c = Run(_root);
        try
        {
            Assert.Contains(mine + @"\alymanping.exe", PageFolder.CommandLine(a.Id), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, await PageFolder.FreeAsync(mine, TimeSpan.FromMilliseconds(300), CancellationToken.None, "alymanping"));
            Assert.True(a.WaitForExit(5000));
            Assert.False(b.HasExited);
            Assert.False(c.HasExited);
            Assert.Equal(0, await PageFolder.FreeAsync(mine, TimeSpan.Zero, CancellationToken.None, "alymanping"));
        }
        finally { foreach (var p in new[] { a, b, c }) if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); } }
    }
}
