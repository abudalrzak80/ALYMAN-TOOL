using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public sealed class ShortcutPlanTests
{
    private const string Exe = @"C:\ALYMAN\ALYMAN.exe";
    private static readonly string Desk = @"C:\Users\shop\Desktop\";

    private static ShortcutWork Run(bool madeBefore = false, bool install = true, Func<string, bool>? exists = null, params ShortcutInfo[] s) =>
        ShortcutPlan.Decide(Exe, s, exists ?? (_ => true), madeBefore, install);

    [Fact]
    public void A_new_shop_pc_gets_one_shortcut()
    {
        var w = Run();
        Assert.True(w.Create);
        Assert.Empty(w.Fix);
        Assert.Equal("ALYMAN TOOL.lnk", ShortcutPlan.Name);
    }

    [Fact]
    public void A_deleted_shortcut_is_not_made_again() => Assert.False(Run(madeBefore: true).Create);

    [Fact]
    public void A_shortcut_with_the_wrong_icon_is_fixed_and_keeps_its_place()
    {
        var mine = new ShortcutInfo(Desk + "اليمان.lnk", Exe, @"C:\Windows\System32\shell32.dll,22");
        var w = Run(s: mine);
        Assert.False(w.Create);                              // the owner's own shortcut is enough
        Assert.Equal([mine], w.Fix);
        Assert.Equal(@"C:\ALYMAN\ALYMAN.exe,0", ShortcutPlan.IconFor(Exe));
    }

    [Theory]
    [InlineData("")]
    [InlineData(",0")]
    [InlineData(@"c:\alyman\alyman.exe,0")]
    public void A_shortcut_that_already_shows_the_program_icon_is_left_alone(string icon)
    {
        var w = Run(s: new ShortcutInfo(Desk + "ALYMAN TOOL.lnk", @"c:\alyman\ALYMAN.EXE", icon));
        Assert.Empty(w.Fix);
        Assert.False(w.Create);
    }

    [Fact]
    public void Other_shortcuts_are_never_touched()
    {
        var w = Run(s:
        [
            new ShortcutInfo(Desk + "Alyman tech.lnk", @"C:\ALYMAN\ALYMAN.cmd", @"C:\Windows\System32\shell32.dll,22"),   // version 10
            new ShortcutInfo(Desk + "UnlockTool.lnk", @"C:\UnlockTool\UnlockTool.exe", ""),
            new ShortcutInfo(Desk + "ALYMAN TOOL.lnk", @"E:\ALYMAN-Kit\ALYMAN.exe", ""),   // another copy that still exists
        ]);
        Assert.Empty(w.Fix);
        Assert.True(w.Create);
    }

    [Fact]
    public void Our_shortcut_follows_the_program_when_it_moved()
    {
        var old = new ShortcutInfo(Desk + "ALYMAN TOOL.lnk", @"D:\Old\ALYMAN.exe", @"D:\Old\ALYMAN.exe,0");
        var w = Run(madeBefore: true, exists: p => p != old.Target, s: old);
        Assert.Equal([old], w.Fix);
        Assert.False(w.Create);
        // but not from a copy that is only passing through (a USB stick, Downloads)
        Assert.Empty(Run(madeBefore: true, install: false, exists: p => p != old.Target, s: old).Fix);
    }

    [Theory]
    [InlineData(@"C:\ALYMAN\ALYMAN.exe", true, true)]
    [InlineData(@"D:\Shop\Tools\ALYMAN.exe", true, true)]
    [InlineData(@"E:\ALYMAN-Kit_SHOP_2026-12-09_1200\ALYMAN.exe", false, false)]   // the USB kit
    [InlineData(@"E:\ALYMAN-Kit_SHOP_2026-12-09_1200\ALYMAN.exe", true, false)]    // …on an external disk
    [InlineData(@"C:\Users\shop\Downloads\ALYMAN.exe", true, false)]
    [InlineData(@"C:\Users\shop\AppData\Local\Temp\x\ALYMAN.exe", true, false)]
    [InlineData(@"C:\Users\shop\AppData\Local\Temp\ALYMAN.exe", true, false)]
    [InlineData(@"ALYMAN.exe", true, false)]
    public void Only_an_installed_copy_puts_a_shortcut_on_the_desktop(string exe, bool fixedDrive, bool want) =>
        Assert.Equal(want, ShortcutPlan.IsInstallPlace(exe, fixedDrive, @"C:\Users\shop\AppData\Local\Temp\"));
}
