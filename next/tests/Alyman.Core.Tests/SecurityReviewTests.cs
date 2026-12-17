using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public sealed class SecurityReviewTests
{
    private static ThreatKind K(string name, int severity = 4, params string[] files) =>
        SecurityReview.Judge(new Detection(name, severity, "", null, files)).Kind;

    [Theory]
    [InlineData("HackTool:Win32/Crack", ThreatKind.ShopTool)]
    [InlineData("HackTool:Win32/Keygen", ThreatKind.ShopTool)]
    [InlineData("HackTool:Win32/AutoKMS", ThreatKind.ShopTool)]
    [InlineData("Trojan:Win32/Wacatac.B!ml", ThreatKind.Suspect)]               // machine learning: often a packed flash tool
    [InlineData("Trojan:Win32/Emotet.A", ThreatKind.Danger)]                    // a signature of known malware
    [InlineData("Backdoor:Win32/Bladabindi!ml", ThreatKind.Suspect)]
    [InlineData("PWS:Win32/RedLine.A", ThreatKind.Danger)]
    [InlineData("Ransom:Win32/Lockbit.A", ThreatKind.Danger)]
    [InlineData("Trojan:Win32/CoinMiner!ml", ThreatKind.Danger)]                // a miner is never a tool
    [InlineData("RemoteAccess:Win32/AnyDesk", ThreatKind.Remote)]
    [InlineData("MonitoringTool:Win32/Ardamax", ThreatKind.Remote)]
    [InlineData("PUA:Win32/Presenoker", ThreatKind.Unwanted)]
    [InlineData("PUADlManager:Win32/OfferCore", ThreatKind.Unwanted)]
    [InlineData("something odd", ThreatKind.Suspect)]
    public void Defenders_name_tells_what_it_is(string name, ThreatKind kind) => Assert.Equal(kind, K(name));

    [Fact]
    public void A_learned_detection_that_starts_with_windows_or_is_severe_counts_as_real()
    {
        Assert.Equal(ThreatKind.Danger, K("Trojan:Win32/Wacatac.B!ml", 4, @"C:\Users\shop\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\x.exe"));
        Assert.Equal(ThreatKind.Danger, K("Trojan:Win32/Wacatac.B!ml", 5));
    }

    [Fact]
    public void An_activator_is_told_apart_from_a_flash_tool() =>
        Assert.Contains("تفعيل", SecurityReview.Judge(new Detection("HackTool:Win32/AutoKMS", 4, "", null, [])).Title, StringComparison.Ordinal);

    [Theory]
    [InlineData(@"file:_C:\ALYMAN\Tools\x.exe", @"C:\ALYMAN\Tools\x.exe")]
    [InlineData(@"regkey:_HKLM\SOFTWARE\x", @"HKLM\SOFTWARE\x")]
    [InlineData(@"C:\plain.exe", @"C:\plain.exe")]
    [InlineData(null, "")]
    public void Resource_paths_lose_defenders_prefix(string? raw, string path) => Assert.Equal(path, SecurityReview.ResourcePath(raw));

    [Theory]
    [InlineData(@"C:\", "path", true)]
    [InlineData(@"D:", "path", true)]
    [InlineData(@"C:\Users\shop\AppData\Local\Temp", "path", true)]
    [InlineData(@"C:\Users\shop\Downloads", "path", true)]
    [InlineData(@"C:\Users\shop", "path", true)]
    [InlineData(@"C:\Windows", "path", true)]
    [InlineData(@"C:\ALYMAN\Tools\UnlockTool", "path", false)]
    [InlineData(".exe", "extension", true)]
    [InlineData("*.dll", "extension", true)]
    [InlineData(".log", "extension", false)]
    [InlineData("powershell.exe", "process", true)]
    [InlineData("UnlockTool.exe", "process", false)]
    public void Wide_exclusions_are_red_flags(string value, string kind, bool risky) =>
        Assert.Equal(risky, SecurityReview.CheckExclusion(value, kind).Risky);

    [Theory]
    [InlineData("chromoting", "Chrome Remote Desktop Service", "Chrome Remote Desktop")]
    [InlineData("AnyDesk", "AnyDesk Service", "AnyDesk")]
    [InlineData("TeamViewer", "TeamViewer", "TeamViewer")]
    [InlineData("RustDesk", "RustDesk Service", "RustDesk")]
    [InlineData("tvnserver", "TightVNC Server", "VNC")]
    [InlineData("Spooler", "Print Spooler", null)]
    [InlineData("WinDefend", "Microsoft Defender Antivirus Service", null)]
    public void Remote_control_programs_are_named(string service, string display, string? product) =>
        Assert.Equal(product, SecurityReview.RemoteProduct(service, display));

    [Fact]
    public void Statuses_and_severities_are_in_words()
    {
        Assert.Equal("بالحجر الصحي", SecurityReview.StatusWords(3));
        Assert.Equal("مسموح (إنت سمحتله)", SecurityReview.StatusWords(5));
        Assert.Equal("خطير", SecurityReview.SeverityWords(5));
        Assert.Equal("مش معروف", SecurityReview.StatusWords(999));
    }

    [Fact]
    public void A_file_infector_says_to_run_the_offline_scan()
    {
        var v = SecurityReview.Judge(new Detection("Virus:Win32/Floxif.H", 5, "", null, []));
        Assert.Equal(ThreatKind.Danger, v.Kind);
        Assert.Contains("Floxif", v.Title, StringComparison.Ordinal);
        Assert.Contains("Defender Offline", v.Advice, StringComparison.Ordinal);
        Assert.Contains("حقيبة النقل", v.Advice, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_real_malware_that_is_still_there_blocks()
    {
        const string Dll = @"C:\Users\ALYMAN\AppData\Local\PMT\tools\adb\AdbWinApi.dll";
        var stillThere = new Detection("Virus:Win32/Floxif.H", 5, "", null, [Dll], Active: false, Present: [Dll]);
        var cleaned = new Detection("Virus:Win32/Floxif.H", 5, "", null, [@"C:\PMT\tools\adb\AdbWinApi.dll"], Active: false, Present: []);
        var activeNoFile = new Detection("Backdoor:Win32/Bladabindi.A", 5, "", null, [], Active: true);
        var shopTool = new Detection("HackTool:Win32/Crack", 4, "", null, [Dll], Active: true, Present: [Dll]);
        var guess = new Detection("Trojan:Win32/Wacatac.B!ml", 4, "", null, [Dll], Active: true, Present: [Dll]);

        var blocking = SecurityReview.ActiveInfections([stillThere, cleaned, activeNoFile, shopTool, guess]);
        Assert.Equal([stillThere, activeNoFile], blocking);
        Assert.Empty(SecurityReview.ActiveInfections([cleaned]));             // removed: the kit may go
    }
}
