namespace Alyman.Windows.Tests;

public class ClaudeAppTests
{
    [Fact]
    public async Task Without_the_app_it_says_so()
    {
        if (!OperatingSystem.IsWindows() || ClaudeApp.Find() is not null) return;
        Assert.Equal(ClaudeGiven.NoApp, await ClaudeApp.GiveAsync(Path.Combine(Path.GetTempPath(), "x.mcpb"), CancellationToken.None));
    }

    [Fact]
    public void The_shortcut_is_written_with_the_file_in_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        string lnk = Path.Combine(Path.GetTempPath(), "alyman-" + Guid.NewGuid().ToString("N") + ".lnk");
        try
        {
            Assert.True(ClaudeApp.Save(lnk, Path.Combine(Environment.SystemDirectory, "cmd.exe"), "\"C:\\a b\\x.mcpb\""));
            dynamic ws = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            Assert.Equal("\"C:\\a b\\x.mcpb\"", (string)ws.CreateShortcut(lnk).Arguments);
        }
        finally { File.Delete(lnk); }
    }

    /// <summary>With Claude's real app installed (the «Claude app» check in CI): the app itself gets the file.</summary>
    [Fact]
    public async Task The_real_app_gets_the_file()
    {
        if (Environment.GetEnvironmentVariable("ALYMAN_REAL_CLAUDE") is not { Length: > 0 } file) return;
        Assert.NotNull(ClaudeApp.Find());
        Assert.Equal(ClaudeGiven.Given, await ClaudeApp.GiveAsync(file, CancellationToken.None));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(file)!, ClaudeApp.ShortcutName)));
    }
}
