using System.Security.AccessControl;
using System.Security.Principal;
using Alyman.Core;
using Alyman.Core.Pc;
using Alyman.Core.Programs;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>«برامج المحل» on a real Windows; with ALYMAN_REAL_PROGRAMS the programs are really fetched and installed.</summary>
[Collection("alone")]           // Windows installs one thing at a time
public sealed class ProgramStoreTests : IDisposable
{
    private sealed class Log : IJobLog
    {
        public List<string> Lines { get; } = [];
        public void Write(LogKind kind, string text) { lock (Lines) Lines.Add(kind + ": " + text); Console.WriteLine(text); }
    }

    private static string Asked => Environment.GetEnvironmentVariable("ALYMAN_REAL_PROGRAMS") ?? string.Empty;

    private readonly string _root = Directory.CreateTempSubdirectory("alyman-programs-").FullName;
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    [Fact]
    public void The_folder_for_installers_is_closed_to_ordinary_users_and_gone_afterwards()
    {
        if (!OperatingSystem.IsWindows()) return;
        string path;
        using (var f = new SafeFolder())
        {
            path = f.Path;
            string sub = f.Sub("one");
            File.WriteAllText(Path.Combine(sub, "setup.exe"), "x");
            foreach (var at in new[] { path, sub })
            {
                var rules = new DirectoryInfo(at).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
                Assert.NotEmpty(rules);
                Assert.All(rules, r => Assert.True(((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
                    || ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid), r.IdentityReference.Value));
            }
        }
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public void The_programs_of_this_Windows_are_written_down_once()
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = ProgramStore.Note(_root);
        Assert.NotEmpty(m.Windows);
        Assert.NotEmpty(m.Now);
        Assert.Empty(m.Before);
        string file = Path.Combine(_root, "Tools", ProgramMemory.FileName);
        var at = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, at);
        ProgramStore.Note(_root);
        Assert.Equal(at, File.GetLastWriteTimeUtc(file));                 // nothing new, nothing written
        Assert.Contains(m.Now, a => a.Site.StartsWith("https://", StringComparison.Ordinal));
    }

    [Fact]
    public void After_a_format_the_shop_sees_what_it_had()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Path.Combine(_root, "Tools"));
        // one that this Windows does not have: another test may have put some of them on it
        var (id, had) = new (string, InstalledApp)[] { ("ultraviewer", new("UltraViewer version 6.6", "6.6", "DucFabulous")), ("hisuite", new("HiSuite", "14", "Huawei")), ("itunes", new("iTunes", "12", "Apple Inc.")) }
            .First(x => ProgramStore.State(ShopPrograms.All.First(p => p.Id == x.Item1)) == ProgramState.Missing);
        var old = ProgramMemory.Empty.Learn("another Windows", [had, new("Chimera Tool", "40", "Chimera", "https://chimera.example.com/"), new("Microsoft Edge", "1", "Microsoft")]);
        File.WriteAllText(Path.Combine(_root, "Tools", ProgramMemory.FileName), ProgramMemory.Serialize(old));
        ShopToolStore.Change(_root, f => ShopTools.Add(f, "Pandora", @"C:\Not There\Pandora.exe", null));
        var look = ProgramStore.Look(_root);
        Assert.Contains(look.Rows, r => r.Program.Id == id && r is { Had: true, Chosen: true });
        Assert.Equal(1, look.Lost);
        Assert.Equal("Chimera Tool", Assert.Single(look.Others).Name);
        Assert.Equal("Pandora", Assert.Single(look.Gone).Name);
        ProgramStore.Forget(_root);
        Assert.Equal(0, ProgramStore.Look(_root).Lost);
    }

    [Fact]
    public async Task What_is_there_already_is_not_installed_again()
    {
        if (!OperatingSystem.IsWindows()) return;
        var here = ShopPrograms.All.Where(p => ProgramStore.State(p) == ProgramState.Here).Take(2).ToList();
        var log = new Log();
        Assert.True((await ProgramStore.InstallAsync(_root, here, log, CancellationToken.None)).Ok);
        Assert.DoesNotContain(log.Lines, l => l.Contains("عم نزّل", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("exit 0", 0)]
    [InlineData("exit 3010", 3010)]
    public async Task An_installer_is_run_to_its_end(string command, int code)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        int told = 0;
        var (got, late) = await SetupRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c \"ping -n 2 127.0.0.1 >nul & " + command + "\"", TimeSpan.FromMinutes(1), () => told++, stop.Token);
        Assert.Equal((code, false), (got, late));
        Assert.Equal(1, told);                                            // the stop button does not cut it off
    }

    [Fact]
    public async Task No_installer_is_started_while_a_flashing_tool_is_open()
    {
        var log = new Log();
        int looks = 0;
        await SetupRunner.WhenClosedAsync(() => ++looks switch { 1 or 2 => ["Chimera"], 3 => ["Chimera", "Pandora"], _ => [] }, TimeSpan.FromMilliseconds(5), log, CancellationToken.None);
        Assert.Equal(4, looks);
        Assert.Equal(2, log.Lines.Count);                                 // told once for each change, not at every look
        Assert.Contains("Pandora", log.Lines[1], StringComparison.Ordinal);

        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SetupRunner.WhenClosedAsync(() => ["Chimera"], TimeSpan.FromMilliseconds(5), log, stop.Token));
    }

    [Fact]
    public async Task A_tool_that_was_opened_during_the_download_holds_the_installer_back()
    {
        if (!OperatingSystem.IsWindows()) return;
        string tool = Path.Combine(_root, "AlymanTestTool.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), tool);
        ShopToolStore.Change(_root, f => ShopTools.Add(f, "TestTool", tool, null));
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tool, "/c \"ping -n 5 127.0.0.1 >nul\"") { UseShellExecute = false, CreateNoWindow = true })!;
        var log = new Log();
        await SetupRunner.WhenClosedAsync(() => ShopToolStore.Open(_root), TimeSpan.FromMilliseconds(200), log, CancellationToken.None);
        Assert.True(p.HasExited);
        Assert.Contains("TestTool", Assert.Single(log.Lines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_installer_that_never_ends_is_ended()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (_, late) = await SetupRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 60 127.0.0.1", TimeSpan.FromSeconds(2), () => { }, CancellationToken.None);
        Assert.True(late);
    }

    /// <summary>Every installer of the catalogue, one by one: the list, the address, the fingerprint, the signature, the run and the name Windows gives it.</summary>
    [Fact]
    public async Task The_programs_asked_for_are_installed()
    {
        if (!OperatingSystem.IsWindows() || Asked.Length == 0) return;
        var programs = ShopPrograms.Asked(Asked, ProgramStore.State);
        Assert.NotNull(programs);
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        foreach (var p in programs) Console.WriteLine(p.Id + ": " + ProgramStore.State(p));
        var log = new Log();
        var r = await ProgramStore.InstallAsync(_root, programs, log, CancellationToken.None);
        foreach (var a in ShopKitStore.Listed(hidden: true).Where(a => a.Site.Length > 0 || programs.Any(p => p.Parts.Any(x => System.Text.RegularExpressions.Regex.IsMatch(a.Name, x.Seen, System.Text.RegularExpressions.RegexOptions.IgnoreCase)))).OrderBy(a => a.Name)) Console.WriteLine("   listed: " + a.Name + " | " + a.Version + " | " + a.Publisher + " | " + a.Site);
        foreach (var p in programs) Console.WriteLine(p.Id + ": " + ProgramStore.State(p));
        Assert.True(r.Ok, string.Join("\n", log.Lines));
        // a part of Windows may wait for the restart; the workflow asks Windows itself about it afterwards
        Assert.All(programs, p => Assert.True(ProgramStore.State(p) == ProgramState.Here || (p.Id == ShopPrograms.NetFx3 && r.RestartNeeded), p.Id));
        Assert.Empty(Directory.GetDirectories(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ALYMAN-Setup-*"));
    }
}
