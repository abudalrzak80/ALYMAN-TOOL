using Alyman.Core.Pc;
using Xunit;

namespace Alyman.Core.Tests;

public class ShopToolsTests
{
    [Theory]
    [InlineData(@"C:\Chimera\ChimeraTool.exe", true)]
    [InlineData(@"D:\أدوات\Pandora\Pandora.exe", true)]
    [InlineData(@"C:\Tools\tool.bat", false)]                 // only programs, never a script
    [InlineData(@"\\server\share\tool.exe", false)]           // never from the network
    [InlineData(@"tool.exe", false)]
    [InlineData(@"C:\Tools\..\Windows\cmd.exe", false)]
    [InlineData(@"C:\a""b.exe", false)]
    public void Only_a_full_local_exe_path_is_taken(string path, bool ok) => Assert.Equal(ok, ShopTools.IsExePath(path));

    [Fact]
    public void A_tool_serves_its_families_and_all_means_every_phone()
    {
        var f = ShopTools.Add(ShopToolFile.Empty, "Chimera", @"C:\Chimera\ChimeraTool.exe", ["Samsung", "Qualcomm", "Nonsense"]);
        var t = Assert.Single(f.Tools);
        Assert.Equal(["Samsung", "Qualcomm"], t.Families);
        Assert.True(ShopTools.Serves(t, "Qualcomm"));
        Assert.False(ShopTools.Serves(t, "MediaTek"));
        var all = Assert.Single(ShopTools.Add(ShopToolFile.Empty, "", @"C:\UT\UnlockTool.exe", []).Tools);
        Assert.Equal([ShopTools.All], all.Families);                 // nothing chosen: every phone
        Assert.Equal("UnlockTool", all.Name);                         // the file's name when none was given
        Assert.True(ShopTools.Serves(all, "None"));
    }

    [Fact]
    public void Adding_the_same_file_again_updates_it_and_the_list_round_trips()
    {
        var f = ShopTools.Add(ShopToolFile.Empty, "Chimera", @"C:\Chimera\ChimeraTool.exe", ["Samsung"]);
        string id = f.Tools[0].Id;
        f = ShopTools.Add(f, "Chimera Tool", @"c:\chimera\chimeratool.exe", ["Qualcomm"]);
        var t = Assert.Single(f.Tools);
        Assert.Equal((id, "Chimera Tool"), (t.Id, t.Name));
        f = ShopTools.SetFamilies(f, id, ["MediaTek", ShopTools.All]);
        Assert.Equal([ShopTools.All], f.Tools[0].Families);
        var back = ShopTools.Parse(ShopTools.Serialize(f));
        Assert.Equal(f.Tools[0], back.Tools[0] with { Families = f.Tools[0].Families });
        Assert.Equal(f.Tools[0].Families, back.Tools[0].Families);
        Assert.Empty(ShopTools.Remove(f, id).Tools);
        Assert.Same(f, ShopTools.Add(f, "x", @"C:\x.bat", []));      // a bad path changes nothing
    }

    [Fact]
    public void A_tampered_list_keeps_only_sane_entries()
    {
        string json = """{"Version":1,"Tools":[{"Id":"a","Name":"ok","Path":"C:\\T\\t.exe","Families":["Samsung"]},{"Id":"b","Name":"bad","Path":"\\\\evil\\x.exe","Families":[]},{"Id":"a","Name":"dup","Path":"C:\\T\\u.exe","Families":[]}]}""";
        var f = ShopTools.Parse(json);
        Assert.Equal("ok", Assert.Single(f.Tools).Name);
        Assert.Empty(ShopTools.Parse("not json").Tools);
    }

    [Fact]
    public void The_desktop_is_offered_without_what_is_listed_this_program_and_windows_own()
    {
        var listed = ShopTools.Add(ShopToolFile.Empty, "Chimera", @"C:\Chimera\ChimeraTool.exe", []);
        DesktopProgram[] desktop =
        [
            new("SamFw Tool", @"C:\SamFwTool\SamFwTool.exe"), new("DFTPRO", @"C:\Program Files (x86)\DFT PRO\DFTPRO.exe"), new("Chimera", @"c:\chimera\chimeratool.exe"),
            new("ALYMAN", @"C:\ALYMAN\ALYMAN.exe"), new("shell", @"C:\Windows\System32\cmd.exe"), new("installer's icon", @"C:\WINDOWS\Installer\{1}\icon.exe"),
            new("DFTPRO (2)", @"C:\PROGRAM FILES (X86)\DFT PRO\DFTPRO.EXE"), new("IMEI", @"D:\files\imei.txt"), new("Win tool", @"C:\WindowsTools\tool.exe"),
        ];
        Assert.Equal(["DFTPRO", "SamFw Tool", "Win tool"], ShopTools.Offer(desktop, listed, @"C:\Alyman\ALYMAN.exe", @"C:\Windows").Select(p => p.Name));
        Assert.False(ShopTools.MayAdd(@"C:\Windows\explorer.exe", @"C:\Windows\"));
        Assert.False(ShopTools.MayAdd(null, @"C:\Windows"));
    }
}
