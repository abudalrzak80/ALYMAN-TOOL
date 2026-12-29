using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public sealed class ShopKitTests
{
    private static KitManifest Kit(string source = "OLD|A1B2", params InstalledApp[] apps) =>
        new(1, "OLD", source, "Windows 10 22H2 (build 19045)", new DateTime(2026, 12, 9, 20, 15, 0), "11.10.0", "ALYMAN-OLD_2026-12-09_20-15", 7, apps);

    [Theory]
    [InlineData("SP Flash Tool", "")]
    [InlineData("QPST 2.7.496", "Qualcomm")]
    [InlineData("Odin3 v3.14", "")]
    [InlineData("UnlockTool", "")]
    [InlineData("Chimera Tool", "Chimera")]
    [InlineData("Samsung USB Driver for Mobile Phones", "Samsung Electronics Co., Ltd.")]
    [InlineData("Research Download R25", "")]
    [InlineData("HiSuite", "Huawei")]
    [InlineData("Mi Flash", "")]
    [InlineData("AnyDesk", "AnyDesk Software GmbH")]
    [InlineData("OPPO PC Suite", "")]
    [InlineData("Infinity-Box CM2", "")]
    [InlineData("Some App", "Xiaomi Inc.")]
    public void Shop_tools_are_recognised(string name, string publisher) => Assert.True(ShopKit.IsShopTool(name, publisher));

    [Theory]
    [InlineData("Google Chrome", "Google LLC")]
    [InlineData("Microsoft Edge", "Microsoft Corporation")]
    [InlineData("VLC media player", "VideoLAN")]
    [InlineData("Adobe Acrobat", "Adobe")]
    [InlineData("Opposite Day", "")]              // "Oppo" only as a whole word
    [InlineData("Honorbuddy", "")]
    [InlineData("Infinity Blade", "")]
    [InlineData("Draft Studio", "")]              // "DFT" only as a whole word
    [InlineData("", "Samsung")]                   // a nameless entry is never listed
    public void Other_programs_are_not_shop_tools(string name, string publisher) => Assert.False(ShopKit.IsShopTool(name, publisher));

    [Fact]
    public void Folder_name_is_safe_whatever_the_machine_is_called()
    {
        var at = new DateTime(2026, 12, 10, 14, 30, 59);
        Assert.Equal("ALYMAN-Kit_SHOP-PC_2026-12-10_1430", ShopKit.FolderName("SHOP-PC", at));
        Assert.Equal("ALYMAN-Kit_a-b-c_2026-12-10_1430", ShopKit.FolderName("a/b\\c", at));
        Assert.Equal("ALYMAN-Kit_PC_2026-12-10_1430", ShopKit.FolderName("..", at));
        Assert.Equal("ALYMAN-Kit_PC_2026-12-10_1430", ShopKit.FolderName("محل", at));
        Assert.Equal(11 + 30 + 16, ShopKit.FolderName(new string('X', 80), at).Length);
    }

    [Theory]
    [InlineData(@"E:\", true)]
    [InlineData(@"Z:\", true)]
    [InlineData(@"e:\", false)]
    [InlineData(@"E:", false)]
    [InlineData(@"E:\kit", false)]
    [InlineData(@"\\server\share\", false)]
    [InlineData(@"E:\..\", false)]
    [InlineData(null, false)]
    public void Only_a_drive_root_is_a_target(string? root, bool ok) => Assert.Equal(ok, ShopKit.IsDriveRoot(root));

    [Fact]
    public void Room_check_keeps_a_margin()
    {
        long gb = 1L << 30;
        Assert.True(ShopKit.Fits(10 * gb, 4 * gb));
        Assert.False(ShopKit.Fits(4 * gb, 4 * gb));
        Assert.True(ShopKit.Fits(4 * gb + ShopKit.Margin, 4 * gb));
        Assert.False(ShopKit.Fits(10 * gb, -1));
    }

    [Fact]
    public void Driver_room_follows_earlier_backups()
    {
        Assert.Equal(2L << 30, ShopKit.DriversEstimate([]));
        Assert.Equal(1200, ShopKit.DriversEstimate([400, 1000, 0]));
    }

    [Fact]
    public void Restore_is_offered_only_on_another_windows_and_only_once()
    {
        string old = ShopKit.Here("old", "a1b2");
        Assert.Equal("OLD|A1B2", old);
        Assert.False(ShopKit.NeedsRestore(null, [], "NEW|X"));
        Assert.False(ShopKit.NeedsRestore(Kit(), [], old));                      // the PC it was made on, same Windows
        Assert.True(ShopKit.NeedsRestore(Kit(), [], ShopKit.Here("OLD", "ffff"))); // same name after a format
        Assert.True(ShopKit.NeedsRestore(Kit(), ["OTHER|1"], "NEW|X"));
        Assert.False(ShopKit.NeedsRestore(Kit(), [" new|x "], "NEW|X"));          // already set up here
    }

    [Fact]
    public void Programs_list_puts_shop_tools_first_without_duplicates()
    {
        var apps = ShopKit.Sort([
            new("VLC media player", "3.0", "VideoLAN"), new("UnlockTool", "2026.11", ""), new("unlocktool", "", ""),
            new("  ", "1", "x"), new("Chimera Tool", "", "Chimera"), new("7-Zip 24.08", "24.08", "Igor Pavlov")]);
        Assert.Equal(["7-Zip 24.08", "Chimera Tool", "UnlockTool", "VLC media player"], apps.Select(a => a.Name));
        var text = ShopKit.AppsText(Kit("OLD|A1B2", [.. apps]));
        Assert.True(text.IndexOf("UnlockTool  2026.11", StringComparison.Ordinal) < text.IndexOf("== باقي البرامج ==", StringComparison.Ordinal));
        Assert.True(text.IndexOf("VLC media player  3.0  (VideoLAN)", StringComparison.Ordinal) > text.IndexOf("== باقي البرامج ==", StringComparison.Ordinal));
    }

    [Fact]
    public void Readme_tells_what_is_inside()
    {
        var r = ShopKit.Readme(Kit("OLD|A1B2", new InstalledApp("Odin3", "", ""), new InstalledApp("VLC", "", "")));
        Assert.Contains("ركّب المحل", r, StringComparison.Ordinal);
        Assert.Contains("(1 أداة محل)", r, StringComparison.Ordinal);
        Assert.Contains("ALYMAN-OLD_2026-12-09_20-15", r, StringComparison.Ordinal);
        Assert.Contains("7 حزمة", r, StringComparison.Ordinal);
    }
}
