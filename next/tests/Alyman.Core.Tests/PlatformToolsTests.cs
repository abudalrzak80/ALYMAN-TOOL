using Alyman.Core.Phone;

namespace Alyman.Core.Tests;

public sealed class PlatformToolsTests
{
    private static string Pkg(string channel, string major, string minor, string micro, string sum, string url, string license = "android-sdk-license") => $"""
        <remotePackage path="platform-tools">
          <type-details xsi:type="generic:genericDetailsType" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"/>
          <revision><major>{major}</major><minor>{minor}</minor><micro>{micro}</micro></revision>
          <display-name>Android SDK Platform-Tools</display-name>
          <uses-license ref="{license}"/>
          <channelRef ref="{channel}"/>
          <archives>
            <archive><complete><size>9562182</size><checksum type="sha1">ea47cb02c83c6194957d618fe62c3d68bccd7f38</checksum><url>platform-tools_r{major}.{minor}.{micro}-linux.zip</url></complete><host-os>linux</host-os></archive>
            <archive><complete><size>8186951</size><checksum type="sha1">{sum}</checksum><url>{url}</url></complete><host-os>windows</host-os></archive>
          </archives>
        </remotePackage>
        """;

    private static string Repo(params string[] packages) => """
        <?xml version="1.0" encoding="UTF-8" standalone="no"?>
        <sdk:sdk-repository xmlns:sdk="http://schemas.android.com/sdk/android/repo/repository2/03">
          <channel id="channel-0">stable</channel>
          <channel id="channel-1">beta</channel>
          <channel id="channel-2">dev</channel>
          <channel id="channel-3">canary</channel>
        """ + string.Concat(packages) + "</sdk:sdk-repository>";

    [Fact]
    public void Only_the_stable_windows_archive_is_taken()
    {
        string xml = Repo(
            Pkg("channel-2", "37", "0", "4", "1f41bf0a29e264e62226a9800c7e5b7c0f2b39e8", "platform-tools_r37.0.4-win.zip", "android-sdk-preview-license"),
            Pkg("channel-0", "37", "0", "3", "d48920e2650321710b4d15d3acd9e277d59cd55b", "platform-tools_r37.0.3-win.zip"));
        var r = PlatformTools.Parse(xml)!;
        Assert.Equal(new Version(37, 0, 3), r.Version);
        Assert.Equal("https://dl.google.com/android/repository/platform-tools_r37.0.3-win.zip", r.Archive.Url.ToString());
        Assert.Equal(8186951, r.Archive.Size);
        Assert.Equal("D48920E2650321710B4D15D3ACD9E277D59CD55B", Convert.ToHexString(r.Archive.Sha1));
    }

    [Fact]
    public void Odd_entries_are_refused()
    {
        Assert.Null(PlatformTools.Parse(Repo(Pkg("channel-0", "37", "0", "3", "not-a-sha1", "platform-tools_r37.0.3-win.zip"))));
        Assert.Null(PlatformTools.Parse(Repo(Pkg("channel-0", "37", "0", "3", "d48920e2650321710b4d15d3acd9e277d59cd55b", "../../evil.zip"))));
        Assert.Null(PlatformTools.Parse(Repo(Pkg("channel-2", "37", "0", "4", "d48920e2650321710b4d15d3acd9e277d59cd55b", "platform-tools_r37.0.4-win.zip"))));   // dev only
        Assert.Null(PlatformTools.Parse("<not xml"));
        Assert.Null(PlatformTools.Parse("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><x>&e;</x>"));
    }

    [Theory]
    [InlineData("Pkg.UserSrc=false\nPkg.Revision=37.0.3\n", "37.0.3")]
    [InlineData("Pkg.Revision = 35.0.2", "35.0.2")]
    [InlineData("Pkg.Revision=36", "36.0.0")]
    [InlineData("nothing here", null)]
    [InlineData(null, null)]
    public void The_installed_version_is_read_from_source_properties(string? text, string? want) =>
        Assert.Equal(want, PlatformTools.InstalledVersion(text)?.ToString(3));

    [Fact]
    public void Adb_needs_its_two_dlls_too()
    {
        Assert.True(PlatformTools.Complete(["adb.exe", "FASTBOOT.EXE", "AdbWinApi.dll", "AdbWinUsbApi.dll", "etc1tool.exe"]));
        Assert.False(PlatformTools.Complete(["adb.exe", "fastboot.exe"]));
    }

    [Fact]
    public void Googles_real_list_parses_when_given()
    {
        // the real file is checked by hand: ALYMAN_REPO_XML=<path to repository2-3.xml> dotnet test
        string? path = Environment.GetEnvironmentVariable("ALYMAN_REPO_XML");
        if (path is null || !File.Exists(path)) return;
        var r = PlatformTools.Parse(File.ReadAllText(path));
        Assert.NotNull(r);
        Assert.EndsWith("-win.zip", r.Archive.Url.ToString(), StringComparison.Ordinal);
    }
}
