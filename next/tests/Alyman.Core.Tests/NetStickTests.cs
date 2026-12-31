using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

public sealed class NetStickTests
{
    // the shape of a real network INF: one list for every Windows 10, another for Windows 11, one not for clients, one not 64-bit
    private const string Inf = """
        [Version]
        Signature   = "$Windows NT$"
        Class       = Net
        ClassGUID   = {4d36e972-e325-11ce-bfc1-08002be10318}
        CatalogFile = net.cat
        DriverVer   = 05/24/2024,10.72.524.2024
        [Manufacturer]
        %Maker% = Cards, NTamd64.10.0, NTamd64.10.0...22000, NTamd64.10.0.3, NTx86.10.0
        %Old%   = Plain
        [Cards.NTamd64.10.0]
        %A% = Install, PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458&REV_16   ; one board
        %A% = Install, PCI\VEN_10EC&DEV_8168&REV_16
        ;%A% = Install, PCI\VEN_10EC&DEV_9999
        [Cards.NTamd64.10.0...22000]
        %A% = Install, PCI\VEN_10EC&DEV_8168, PCI\VEN_10EC&DEV_8125
        [Cards.NTamd64.10.0.3]
        %A% = Install, PCI\VEN_10EC&DEV_1111
        [Cards.NTx86.10.0]
        %A% = Install, PCI\VEN_10EC&DEV_2222
        [Plain]
        %A% = Install, PCI\VEN_10EC&DEV_3333
        """;

    private static PcPart Part(string bus, string cls, int code, params string[] ids) => new(bus + @"\X\1", "Network Controller", cls, string.Empty, ids, code, string.Empty, string.Empty, string.Empty, null, string.Empty);

    [Fact]
    public void An_inf_is_read_for_one_windows_and_only_whole_ids_count()
    {
        var ten = WindowsFit.IdsFor(Inf, 19045);
        Assert.Equal([@"PCI\VEN_10EC&DEV_8168&REV_16", @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458&REV_16"], ten.Order(StringComparer.Ordinal));
        Assert.Equal([@"PCI\VEN_10EC&DEV_8125", @"PCI\VEN_10EC&DEV_8168"], WindowsFit.IdsFor(Inf, 22631).Order(StringComparer.Ordinal));
        Assert.Empty(WindowsFit.IdsFor("[Version]\r\nClass=Net", 19045));

        // the same board: exactly named; the same chip on another board: only what does not name a board
        Assert.Equal(0, NetStick.Rank(ten, Part("PCI", "", 28, @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458&REV_16", @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458", @"PCI\VEN_10EC&DEV_8168&REV_16")));
        Assert.Equal(2, NetStick.Rank(ten, Part("PCI", "", 28, @"PCI\VEN_10EC&DEV_8168&SUBSYS_11111111&REV_16", @"PCI\VEN_10EC&DEV_8168&SUBSYS_11111111", @"PCI\VEN_10EC&DEV_8168&REV_16")));
        Assert.Null(NetStick.Rank(ten, Part("PCI", "", 28, @"PCI\VEN_10EC&DEV_8168&SUBSYS_11111111&REV_15", @"PCI\VEN_10EC&DEV_8168&REV_15", @"PCI\VEN_10EC&DEV_8168", @"PCI\CC_0200")));
        Assert.Equal((new DateTime(2024, 5, 24), "10.72.524.2024"), NetStick.DriverVersion(Inf));
        Assert.Equal((DateTime.MinValue, ""), NetStick.DriverVersion("DriverVer = 99/99/2020"));
        Assert.Equal((new DateTime(2026, 4, 7), "10.80.50.407"), NetStick.DriverVersion("[Version]\r\nDriverVer = 04/07/2026,10.080.50.0407\r\n"));
        Assert.Equal("6.0.0.10", NetStick.DriverVersion("DriverVer=1/2/2020 , 6.00.000.10").Version);
    }

    [Fact]
    public void Of_two_lists_for_the_same_windows_the_one_for_workstations_counts()
    {
        // Intel's I219 package: the servers' list first and shorter, the laptops' cards only in the other
        const string intel = """
            [Version]
            Class = Net
            [Manufacturer]
            %Intel% = Intel, NTamd64.10.0...17763, NTamd64.10.0.1..17763,  NTamd64.10.0...18362, NTamd64.10.0.1..18362
            [Intel.NTamd64.10.0.1..17763]
            %E% = E, PCI\VEN_8086&DEV_15BC
            [Intel.NTamd64.10.0.1..18362]
            %E% = E, PCI\VEN_8086&DEV_15BC, PCI\VEN_8086&DEV_0D4D
            %E% = E, PCI\VEN_8086&DEV_0D4D
            [Intel.NTamd64.10.0...17763]
            %E% = E, PCI\VEN_8086&DEV_15B7
            [Intel.NTamd64.10.0...18362]
            %E% = E, PCI\VEN_8086&DEV_15B7
            """;
        Assert.Equal([@"PCI\VEN_8086&DEV_0D4D", @"PCI\VEN_8086&DEV_15BC"], WindowsFit.IdsFor(intel, 19045).Order(StringComparer.Ordinal));
        Assert.Equal([@"PCI\VEN_8086&DEV_15BC"], WindowsFit.IdsFor(intel, 17763));
        Assert.True(WindowsFit.InfFits(intel, AutoHeal.Keys([@"PCI\VEN_8086&DEV_0D4D&SUBSYS_00008086"]), 19045));
        Assert.False(WindowsFit.InfFits(intel, AutoHeal.Keys([@"PCI\VEN_8086&DEV_0D4D&SUBSYS_00008086"]), 17763));
    }

    [Fact]
    public void What_a_whole_kind_of_card_shares_never_matches()
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"PCI\CC_0200", @"USB\Class_FF", @"PCI\VEN_10EC&CC_0200" };
        Assert.Null(NetStick.Rank(all, Part("PCI", "", 28, @"PCI\VEN_10EC&DEV_8168", @"PCI\VEN_10EC&CC_0200", @"PCI\CC_0200")));
    }

    [Fact]
    public void A_network_card_is_known_by_what_it_says_itself()
    {
        var wifi = Part("PCI", "", 28, @"PCI\VEN_8086&DEV_2723&SUBSYS_00848086&REV_1A", @"PCI\VEN_8086&DEV_2723&CC_028000", @"PCI\VEN_8086&CC_0280");
        var lan = Part("PCI", "", 28, @"PCI\VEN_10EC&DEV_8168", @"PCI\VEN_10EC&DEV_8168&CC_020000");
        var smbus = Part("PCI", "", 28, @"PCI\VEN_8086&DEV_A2A3", @"PCI\VEN_8086&DEV_A2A3&CC_0C0500");
        var stick = Part("USB", "", 28, @"USB\VID_0BDA&PID_B812&REV_0210", @"USB\VID_0BDA&PID_B812");
        var printer = Part("USB", "", 28, @"USB\VID_04A9&PID_1909");
        Assert.True(NetStick.LooksLikeNetwork(wifi)); Assert.True(NetStick.IsWireless(wifi)); Assert.Equal("Intel", NetStick.MakerOf(wifi.Ids));
        Assert.True(NetStick.LooksLikeNetwork(lan)); Assert.False(NetStick.IsWireless(lan)); Assert.Equal("Realtek", NetStick.MakerOf(lan.Ids));
        Assert.True(NetStick.LooksLikeNetwork(stick)); Assert.Null(NetStick.IsWireless(stick));
        Assert.False(NetStick.LooksLikeNetwork(smbus));
        Assert.False(NetStick.LooksLikeNetwork(printer));
        Assert.True(NetStick.IsDriverCd(Part("USB", "USB", 0, @"USB\VID_0BDA&PID_1A2B&REV_0000")));
        Assert.False(NetStick.IsDriverCd(stick));
    }

    [Theory]
    [InlineData("Realtek LAN", "10.72.524.2024", "758485ED-1111-2222-3333-444444444444", "Realtek-LAN_10.72.524.2024_758485ed")]
    [InlineData("واي فاي ../..", "", "abcdef12-0000", "Net_0_abcdef12")]
    [InlineData(@"..\..\Windows", "1/2", "a", "Windows_1-2_a")]
    public void A_package_gets_a_plain_folder_name(string name, string version, string id, string folder)
    {
        Assert.Equal(folder, NetStick.FolderFor(name, version, id));
        Assert.True(NetStick.IsFolder(folder));
    }

    [Fact]
    public void Nothing_on_the_list_leads_out_of_the_stick()
    {
        foreach (var bad in new[] { "..", ".", "a..b", @"a\b", "a/b", "", @"C:\x", " x", null }) Assert.False(NetStick.IsFolder(bad), bad);
        foreach (var bad in new[] { "../x.sys", "a/../../x", @"\x", "/x", "C:x", "a//b", "", ".", null }) Assert.False(NetStick.IsInside(bad), bad);
        Assert.True(NetStick.IsInside("x.sys")); Assert.True(NetStick.IsInside("x64/x.sys"));

        var fine = new StickPackage("id-1", "Realtek", "1.0", "Realtek_1.0_id-1", false, [new("net.inf", 10, "AA")]);
        var m = new StickManifest(1, new DateTime(2026, 12, 25), "11.40.0", "FF", [fine, fine with { Folder = @"..\Windows" }, fine with { Files = [new("../../evil", 1, "BB")] }]);
        var back = NetStick.Read(NetStick.Write(m))!;
        Assert.Equal("Realtek_1.0_id-1", Assert.Single(back.Packages).Folder);
        Assert.Equal(m.Made, back.Made);
        foreach (var bad in new[] { null, "", "x", "[]", "null", "{}", "{\"format\":2,\"packages\":[]}", "{\"format\":1,\"packages\":[null]}" })
            Assert.True(NetStick.Read(bad) is null or { Packages.Count: 0 }, bad);
    }

    [Fact]
    public void A_card_the_stick_did_not_have_comes_back_to_the_shop_as_a_part_to_look_up()
    {
        var at = new DateTime(2026, 12, 25, 12, 0, 0);
        string[] ids = [@"pci\ven_10ec&dev_c852&subsys_88e1103c&rev_01", @"PCI\VEN_10EC&DEV_C852", @"PCI\CC_0280"];
        IReadOnlyList<StickNeed> list = [];
        list = NetStick.AddNeed(list, new StickNeed("Network\r\nController", 22631, ids, at));
        list = NetStick.AddNeed(list, new StickNeed("again", 22631, ids, at.AddDays(1)));          // the same card once
        list = NetStick.AddNeed(list, new StickNeed("again", 19045, ids, at));                     // for another Windows it is another driver
        list = NetStick.AddNeed(list, new StickNeed("no ID", 19045, [@"PCI\CC_0280"], at));
        Assert.Equal(2, list.Count);

        var back = NetStick.ReadNeeds(NetStick.WriteNeeds(list));
        Assert.Equal([22631, 19045], back.Select(n => n.Build));
        Assert.Equal([@"PCI\VEN_10EC&DEV_C852&SUBSYS_88E1103C&REV_01", @"PCI\VEN_10EC&DEV_C852"], back[0].Ids);
        var part = NetStick.PartFor(back[0]);
        Assert.Equal(PartNeed.Missing, PcParts.Need(part));
        Assert.Equal(back[0].Ids[0], PcParts.Queries(part)[0]);

        foreach (var bad in new[] { null, "", "{}", "[null]", "[{\"name\":\"x\"}]", "[{\"name\":\"x\",\"build\":19045,\"ids\":[\"PCI\\\\VEN_10EC&DEV_8168 & del\"]}]", "[{\"build\":5,\"ids\":[\"USB\\\\VID_0BDA&PID_8153\"]}]" })
            Assert.Empty(NetStick.ReadNeeds(bad));
        IReadOnlyList<StickNeed> many = [];
        for (int i = 0; i < 100; i++) many = NetStick.AddNeed(many, new StickNeed("x", 19045, [@"USB\VID_0BDA&PID_" + i.ToString("X4", System.Globalization.CultureInfo.InvariantCulture)], at));
        Assert.Equal(30, many.Count);
        Assert.Equal(@"USB\VID_0BDA&PID_0063", many[^1].Ids[0]);
    }

    [Fact]
    public void Only_the_drivers_own_files_go_on_the_stick_and_nothing_strange_stays_beside_the_program()
    {
        string[] infs = ["[SourceDisksFiles]\r\nNetwbw02.sys = 1\r\nRtkService.exe = 1"];
        foreach (var good in new[] { "Netwbw02.sys", "netwbw02.cat", "x.dll", "fw.dat", "rtkservice.EXE" }) Assert.True(NetStick.Belongs(good, infs), good);
        foreach (var bad in new[] { "Setup.exe", "WiFi.msi", "run.cmd" }) Assert.False(NetStick.Belongs(bad, infs), bad);
        foreach (var bad in new[] { "version.dll", "ALYMAN.exe.local", "x.exe", "autorun.inf", "photo.lnk", "ALYMAN.exe.config" }) Assert.True(NetStick.IsStranger(bad), bad);
        foreach (var ours in new[] { NetStick.ExeName, NetStick.ManifestName, NetStick.NeededName, NetStick.ReadmeName, "version.dll.blocked", "photo.jpg" }) Assert.False(NetStick.IsStranger(ours), ours);
    }

    [Fact]
    public void The_window_says_what_to_do_next()
    {
        Assert.Contains("عرّف كل شي", NetStick.Headline(1, 0, 0, 0, false));
        Assert.Contains("كرتين شبكة", NetStick.Headline(2, 1, 1, 0, true));
        Assert.Contains("واي فاي", NetStick.Headline(0, 0, 1, 0, false));
        Assert.Contains("سجّلته عليها", NetStick.Headline(0, 1, 0, 0, false));
        Assert.Contains("بيجيب تعريف كل القطع", NetStick.Headline(0, 1, 1, 0, true));
        Assert.Contains("بيجيب تعريف كل القطع", NetStick.Headline(0, 1, 1, 0, true, done: true));         // a card is still without one
        Assert.Contains("جاهز ✔", NetStick.Headline(0, 0, 1, 0, true, done: true));
        Assert.Contains("مطفي", NetStick.Headline(0, 0, 0, 1, false));
        Assert.Contains("ما لقيت", NetStick.Headline(0, 0, 0, 0, false));
        Assert.Equal(["كرت شبكة واحد", "كرتين شبكة", "3 كروت شبكة", "11 كرت شبكة"], new[] { 1, 2, 3, 11 }.Select(NetStick.Cards));
        string text = NetStick.Readme(new StickManifest(1, new DateTime(2026, 12, 25), "11.40.0", "", []));
        Assert.Contains("2026-12-25", text); Assert.Contains(NetStick.ExeName, text); Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void Every_package_of_the_list_is_one_exact_file_on_microsofts_servers()
    {
        var all = NetPackages.All;
        Assert.True(all.Count >= 60, all.Count + " packages");
        Assert.Equal(all.Count, all.Select(p => p.UpdateId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(all.Count, all.Select(p => p.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(all, p =>
        {
            Assert.True(Guid.TryParse(p.UpdateId, out _), p.UpdateId);
            Assert.True(DriverCatalog.IsTrustedDownload(p.Url), p.Url.ToString());
            Assert.Equal(32, Convert.FromHexString(p.Sha256).Length);
            Assert.InRange(p.Bytes, 5_000, 150_000_000);
            Assert.True(NetStick.IsFolder(p.Folder), p.Folder);
        });
        Assert.InRange(all.Sum(p => p.Bytes), 100L << 20, 800L << 20);
    }
}
