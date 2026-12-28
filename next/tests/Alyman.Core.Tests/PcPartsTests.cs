using Alyman.Core.Drivers;
using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

/// <summary>Drivers for any PC: which parts are looked up, what is for them, and what Windows would take.</summary>
public sealed class PcPartsTests
{
    private const string Lan = @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458&REV_16";
    private static readonly string[] LanIds = [Lan, @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458", @"PCI\VEN_10EC&DEV_8168&CC_020000", @"PCI\VEN_10EC&DEV_8168&REV_16", @"PCI\VEN_10EC&DEV_8168", @"PCI\VEN_10EC&CC_020000", @"PCI\CC_0200"];

    private static PcPart Part(string cls = "Net", int code = 0, string inf = "oem12.inf", string provider = "Realtek", string version = "10.38.1118.2019", string? date = "2019-11-18",
        string matched = @"PCI\VEN_10EC&DEV_8168&REV_16", string[]? ids = null, string? id = null) =>
        new((id ?? (ids ?? LanIds)[0]) + @"\4&1", "Part", cls, "{4d36e972-e325-11ce-bfc1-08002be10318}", ids ?? LanIds, code, inf, provider, version,
            date is null ? null : DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), matched);

    private static PcPart Bare(string[]? ids = null) => Part(cls: "", code: 28, inf: "", provider: "", version: "", date: null, matched: "", ids: ids);
    private static PcPart OnWindowsOwn(string cls, string[] ids, string inf) => Part(cls, inf: inf, provider: "Microsoft", version: "10.0.19041.1", date: "2006-06-21", matched: ids[^1], ids: ids);

    private static CatalogDetail Detail(string version, string date, params string[] ids) =>
        new("Realtek Net Driver Update (" + version + ")", "Networking", "Realtek", version, DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), ids);

    // ---------- the update's own page ----------

    [Fact]
    public void The_updates_page_says_the_date_the_version_and_the_exact_devices()
    {
        var d = DriverCatalog.ParseDetail(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "catalog-detail-realtek.html")));
        Assert.NotNull(d);
        Assert.Equal("Realtek Net Driver Update (10.80.407.2026)", d.Title);
        Assert.Equal("Networking", d.Class);
        Assert.Equal("10.80.407.2026", d.Version);
        Assert.Equal(new DateTime(2026, 4, 7), d.Date);
        Assert.Equal([@"PCI\VEN_10EC&DEV_8168&SUBSYS_8D32103C&REV_1B", @"PCI\VEN_10EC&DEV_8168&SUBSYS_8D33103C&REV_1B",
            @"PCI\VEN_10EC&DEV_8168&SUBSYS_8D35103C&REV_1B", @"PCI\VEN_10EC&DEV_8168&SUBSYS_8D37103C&REV_1B"], d.HardwareIds);      // and nothing of the box after it
        Assert.False(d.OnePart);
        Assert.Equal(PartVerdict.NotForIt, PcParts.Judge(Bare(), d));       // it is newer than any, and only for one brand's computers
    }

    [Fact]
    public void Another_page_is_not_an_update()
    {
        Assert.Null(DriverCatalog.ParseDetail("<html><body>The website has encountered a problem</body></html>"));
        Assert.Throws<ArgumentException>(() => DriverCatalog.DetailUrl("x&y=1"));
        Assert.Throws<ArgumentException>(() => DriverCatalog.DetailUrl("../../etc"));
    }

    [Fact]
    public void A_page_says_not_for_it_only_when_it_is_sure()
    {
        var other = Detail("1.0", "2024-01-01", @"PCI\VEN_10EC&DEV_8168&SUBSYS_8D32103C&REV_1B");
        Assert.True(DriverCatalog.SaysNotFor(other, LanIds, exact: true));
        Assert.False(DriverCatalog.SaysNotFor(null, LanIds, exact: true));
        Assert.False(DriverCatalog.SaysNotFor(other with { HardwareIds = [] }, LanIds, exact: true));
        Assert.False(DriverCatalog.SaysNotFor(other with { HardwareIds = Enumerable.Range(0, 300).Select(i => @"PCI\VEN_1&DEV_" + i).ToList() }, LanIds, exact: true));      // one part of a longer list
        // a bare VID/PID, before the phone is there: a longer form of it is for it
        var phone = Detail("1.0", "2024-01-01", @"USB\VID_0E8D&PID_0003&REV_0100");
        Assert.False(DriverCatalog.SaysNotFor(phone, [@"USB\VID_0E8D&PID_0003"], exact: false));
        Assert.True(DriverCatalog.SaysNotFor(phone, [@"USB\VID_0E8D&PID_2000"], exact: false));
    }

    [Theory]
    [InlineData("""<span id="ctl00_catalogBody_searchDuration">1 - 25 of 601 (page 1 of 25)</span>""", 601)]
    [InlineData("""<span id="ctl00_catalogBody_searchDuration">1 - 25 of 1,000 (page 1 of 40)</span>""", 1000)]
    [InlineData("""<span id="ctl00_catalogBody_searchDuration">1 - 7 of 7 (page 1 of 1)</span>""", 7)]
    [InlineData("nothing", 25)]
    public void The_search_says_how_many_rows_it_has(string html, int total) => Assert.Equal(total, DriverCatalog.Total(html, total == 7 ? 7 : 25));

    [Fact]
    public void The_next_pages_have_their_number_in_the_address()
    {
        Assert.DoesNotContain("&p=", DriverCatalog.SearchUrl(@"PCI\VEN_1&DEV_2").AbsoluteUri, StringComparison.Ordinal);
        Assert.EndsWith("DEV_2&p=3", DriverCatalog.SearchUrl(@"PCI\VEN_1&DEV_2", 3).AbsoluteUri.Replace("%26", "&", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    // ---------- which parts ----------

    [Fact]
    public void Parts_without_a_driver_or_on_windows_general_one_are_looked_up()
    {
        Assert.Equal(PartNeed.Missing, PcParts.Need(Bare()));
        Assert.Equal(PartNeed.Missing, PcParts.Need(Part(code: 10)));
        Assert.Equal(PartNeed.Newer, PcParts.Need(Part()));
        string[] gpu = [@"PCI\VEN_10DE&DEV_1C82&SUBSYS_37471458&REV_A1", @"PCI\VEN_10DE&DEV_1C82", @"PCI\CC_0300"];
        Assert.Equal(PartNeed.Generic, PcParts.Need(OnWindowsOwn("Display", gpu, "display.inf")));
        string[] sound = [@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0887&SUBSYS_1458A182&REV_1003", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0887", @"HDAUDIO\FUNC_01"];
        Assert.Equal(PartNeed.Generic, PcParts.Need(OnWindowsOwn("MEDIA", sound, "hdaudio.inf")));
        // the microphones of a Ryzen laptop
        string[] amd = [@"ACP\DEVTYPE_0003&DEVREV_0000&VEN_1022&DEV_15E2&SUBSYS_103C8D08&REV_60", @"ACP\DEVTYPE_0003&DEVREV_0000&VEN_1022&DEV_15E2&SUBSYS_103C8D08", @"ACP\DEVTYPE_0003&DEVREV_0000&VEN_1022&DEV_15E2&REV_60", @"ACP\DEVTYPE_0003"];
        Assert.Equal(PartNeed.Missing, PcParts.Need(Bare(amd)));
        Assert.Equal([amd[2], amd[0], amd[1], @"ACP\DEVTYPE_0003&DEVREV_0000&VEN_1022&DEV_15E2"], PcParts.Queries(Bare(amd)));
    }

    [Theory]
    [InlineData(@"USB\VID_0B05&PID_17D2&REV_0000")]
    [InlineData(@"USB\VID_17EF&PID_7205&REV_3103")]
    [InlineData(@"USB\VID_0E8D&PID_7961&REV_0100&MI_03")]
    [InlineData(@"USB\VID_04E8&PID_A101&REV_3000")]
    public void A_network_adapter_under_a_phone_makers_number_is_looked_up_like_any_other(string id) =>
        Assert.Equal(PartNeed.Missing, PcParts.Need(Bare([id, @"USB\Class_FF&SubClass_FF&Prot_FF", @"USB\Class_FF"])));

    [Theory]
    [InlineData(@"ROOT\BASICDISPLAY", "Display", 0)]
    [InlineData(@"SWD\PRINTENUM\X", "PrintQueue", 0)]
    [InlineData(@"SCSI\DISK&VEN_NVME", "DiskDrive", 0)]
    [InlineData(@"DISPLAY\GSM5B08", "Monitor", 0)]
    [InlineData(@"ACPI\PNP0C0A", "Battery", 0)]
    [InlineData(@"PCI\VEN_8086&DEV_A282&SUBSYS_B0051458&REV_00", "HDC", 0)]      // Windows' own is right for it
    [InlineData(@"PCI\VEN_10EC&DEV_8168&REV_16", "Net", 22)]                    // switched off by hand
    [InlineData(@"USB\VID_0D8C&PID_0014&REV_0100", "MEDIA", 0)]                 // a USB headset
    [InlineData(@"USB\VID_04E8&PID_6860&REV_0504", "WPD", 28)]                  // a phone: it has its own way
    [InlineData(@"USB\VID_0E8D&PID_0003&REV_0100", "", 28)]
    [InlineData(@"USB\VID_1234&PID_5678&REV_0100", "USB", 43)]                  // the cable or the device itself
    public void The_rest_is_left_alone(string id, string cls, int code) =>
        Assert.Equal(PartNeed.None, PcParts.Need(Part(cls, code, code == 28 ? "" : "machine.inf", "Microsoft", "10.0.19041.1", "2006-06-21", id, [id])));

    [Fact]
    public void The_search_goes_from_this_very_board_to_the_chip()
    {
        Assert.Equal([Lan, @"PCI\VEN_10EC&DEV_8168&SUBSYS_E0001458", @"PCI\VEN_10EC&DEV_8168"], PcParts.Queries(Part()));
        Assert.Equal([@"USB\VID_0BDA&PID_8153&REV_3100", @"USB\VID_0BDA&PID_8153"], PcParts.Queries(Bare([@"USB\VID_0BDA&PID_8153&REV_3100", @"USB\VID_0BDA&PID_8153"])));
        Assert.Equal([@"ACPI\INT33D5", @"ACPI\VEN_INT&DEV_33D5"], PcParts.Queries(Bare([@"ACPI\VEN_INT&DEV_33D5", @"ACPI\INT33D5", "*INT33D5"])));      // the short one: the library has nothing under the long one
        Assert.Equal([@"ACPI\AMDI0030", @"ACPI\VEN_AMDI&DEV_0030"], PcParts.Queries(Bare([@"ACPI\VEN_AMDI&DEV_0030", @"ACPI\AMDI0030", "*AMDI0030"])));
        Assert.Equal([@"ACPI\LEN0268"], PcParts.Queries(Bare([@"ACPI\LEN0268"])));
        Assert.Empty(PcParts.Queries(Bare([@"ACPI\PNP0C0A"])));
    }

    // ---------- what is offered is what Windows would take ----------

    [Fact]
    public void An_exact_newer_driver_is_offered_and_an_older_or_the_same_one_is_not()
    {
        var part = Part();
        Assert.Equal(PartVerdict.Offer, PcParts.Judge(part, Detail("10.56.119.2022", "2022-01-19", Lan)));
        Assert.Equal(PartVerdict.NotNewer, PcParts.Judge(part, Detail("10.38.1118.2019", "2019-11-18", Lan)));
        Assert.Equal(PartVerdict.NotNewer, PcParts.Judge(part, Detail("10.38.1118.2019", "2019-11-17", Lan)));       // the library writes the day before
        Assert.Equal(PartVerdict.NotNewer, PcParts.Judge(part, Detail("10.20.1.2017", "2017-01-01", Lan)));
        Assert.Equal(PartVerdict.NotForIt, PcParts.Judge(part, Detail("10.80.1.2026", "2026-01-01", @"PCI\VEN_10EC&DEV_8168&SUBSYS_8D32103C&REV_1B")));
        Assert.Equal(PartVerdict.NotForIt, PcParts.Judge(part, Detail("10.80.1.2026", "2026-01-01", @"PCI\CC_0200")));       // a whole kind of device is no match
    }

    [Fact]
    public void Windows_keeps_the_driver_that_names_the_part_more_exactly()
    {
        var part = Part(matched: Lan);
        Assert.Equal(PartVerdict.WindowsKeepsOld, PcParts.Judge(part, Detail("10.80.1.2026", "2026-01-01", @"PCI\VEN_10EC&DEV_8168")));
        Assert.Equal(PartVerdict.Offer, PcParts.Judge(part, Detail("10.80.1.2026", "2026-01-01", @"PCI\VEN_10EC&DEV_8168", Lan)));
    }

    [Fact]
    public void For_a_part_without_a_driver_any_that_is_for_it_will_do_but_not_the_one_that_fails()
    {
        Assert.Equal(PartVerdict.Offer, PcParts.Judge(Bare(), Detail("9.1.410.2015", "2015-04-10", @"PCI\VEN_10EC&DEV_8168")));
        Assert.Equal(PartVerdict.NotNewer, PcParts.Judge(Part(code: 10, version: "9.1.410.2015"), Detail("9.1.410.2015", "2015-04-10", Lan)));
        Assert.Equal(PartVerdict.Offer, PcParts.Judge(Part(code: 10), Detail("9.1.410.2015", "2015-04-10", Lan)));       // an older one that works is better than a newer one that does not
    }

    [Fact]
    public void Only_an_inf_of_the_same_kind_is_given_to_the_part()
    {
        Assert.Equal("{4d36e972-e325-11ce-bfc1-08002be10318}", PcParts.InfClass("[Version]\r\nSignature=\"$Windows NT$\"\r\nClassGUID = {4D36E972-E325-11CE-BFC1-08002BE10318}\r\n"));
        Assert.True(PcParts.SameKind(Part(), "{4d36e972-e325-11ce-bfc1-08002be10318}"));
        Assert.False(PcParts.SameKind(Part(), "{4d36e96c-e325-11ce-bfc1-08002be10318}"));
        Assert.False(PcParts.SameKind(Part() with { ClassGuid = "" }, PcParts.ExtensionClass));
        Assert.True(PcParts.SameKind(Part() with { ClassGuid = "" }, "{4d36e96c-e325-11ce-bfc1-08002be10318}"));
    }

    // ---------- finding it in a big library ----------

    private static CatalogRow Row(int n, string date, string title = "Realtek - Net - 1.0", string products = "Windows 10, Vibranium and later, Servicing Drivers", long bytes = 1000) =>
        new(Id(n), title, products, "Drivers (Other Hardware)", DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), string.Empty, bytes);

    private static string Id(int n) => n.ToString("x8", System.Globalization.CultureInfo.InvariantCulture) + "-0000-0000-0000-000000000000";

    private sealed class Library
    {
        public Dictionary<string, List<CatalogRow>> Rows { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, CatalogDetail> Pages { get; } = new(StringComparer.Ordinal);
        public List<string> Searches { get; } = [];
        public List<string> Looks { get; } = [];

        public PcPartFinder Finder(int build = 19044) => new(build, 3L << 30, (q, page, _) =>
        {
            lock (Searches) Searches.Add(q + "#" + page);
            var all = Rows.GetValueOrDefault(q) ?? [];
            return Task.FromResult(new CatalogPage(all.Skip(page * DriverCatalog.PageRows).Take(DriverCatalog.PageRows).ToList(), all.Count));
        }, (id, _) => { lock (Looks) Looks.Add(id); return Task.FromResult(Pages.GetValueOrDefault(id)); });
    }

    [Fact]
    public async Task The_newest_that_is_for_the_part_is_found_behind_those_for_one_brand()
    {
        const string chip = @"PCI\VEN_10EC&DEV_8168", hp = @"PCI\VEN_10EC&DEV_8168&SUBSYS_8D32103C&REV_1B";
        var lib = new Library();
        // the plain search: full of drivers for a newer Windows
        lib.Rows[chip] = [.. Enumerable.Range(0, 60).Select(i => Row(1000 + i, "2026-09-01", products: "Windows 11 Client, version 24H2 and later"))];
        // the same with this Windows' word: two pages of one brand's, and then its own
        lib.Rows[chip + " Vibranium"] = [.. Enumerable.Range(0, 40).Select(i => Row(i, "2026-08-01")), Row(500, "2024-08-15"), Row(501, "2020-01-01")];
        for (int i = 0; i < 40; i++) lib.Pages[Id(i)] = Detail("10.80.1.2026", "2026-07-30", hp);
        lib.Pages[Id(500)] = Detail("10.60.1.2024", "2024-08-14", chip);
        lib.Pages[Id(501)] = Detail("10.30.1.2020", "2020-01-01", chip);

        var hit = await lib.Finder().FindAsync(Bare(), CancellationToken.None);
        Assert.Equal(Id(500), hit?.Row.Id);
        Assert.Equal("10.60.1.2024", hit?.Detail.Version);
        Assert.DoesNotContain(lib.Looks, l => l.StartsWith("000003e", StringComparison.Ordinal));      // not one page of the other Windows' was read
        Assert.Equal(lib.Looks.Count, lib.Looks.Distinct().Count());

        // the next part of the same chip asks for nothing again
        var finder = lib.Finder();
        await finder.FindAsync(Bare(), CancellationToken.None);
        int searches = lib.Searches.Count, looks = lib.Looks.Count;
        Assert.NotNull(await finder.FindAsync(Bare() with { InstanceId = Lan + @"\5&2" }, CancellationToken.None));
        Assert.Equal((searches, looks), (lib.Searches.Count, lib.Looks.Count));
    }

    [Fact]
    public async Task A_part_with_the_newest_driver_costs_few_questions()
    {
        var lib = new Library();
        lib.Rows[Lan] = [Row(1, "2022-01-20"), Row(2, "2021-01-01"), Row(3, "2020-01-01")];
        lib.Pages[Id(1)] = Detail("10.56.119.2022", "2022-01-19", Lan);
        Assert.Null(await lib.Finder().FindAsync(Part(version: "10.56.119.2022", date: "2022-01-19"), CancellationToken.None));
        Assert.Equal([Id(1)], lib.Looks);

        // everything there was published before the installed one was made: no page is read at all
        lib.Looks.Clear();
        Assert.Null(await lib.Finder().FindAsync(Part(version: "10.70.1.2025", date: "2025-02-01"), CancellationToken.None));
        Assert.Empty(lib.Looks);
        // and a part that needs nothing is not even searched for
        lib.Searches.Clear();
        Assert.Null(await lib.Finder().FindAsync(Part(code: 22), CancellationToken.None));
        Assert.Empty(lib.Searches);
    }

    [Fact]
    public async Task Add_ons_firmware_and_other_processors_are_passed_over()
    {
        var lib = new Library();
        lib.Rows[Lan] = [Row(1, "2026-01-01", "Realtek Extension Driver Update (1.2)"), Row(2, "2026-01-01", "Intel SoftwareComponent Driver Update (3.4)"),
            Row(3, "2026-01-01", "Dell, Inc. Firmware Driver Update (1.1)"), Row(4, "2026-01-01", "Realtek - Net - 9 ARM64"), Row(5, "2025-01-01")];
        foreach (var n in new[] { 1, 2, 3, 4, 5 }) lib.Pages[Id(n)] = Detail("10.8" + n + ".1.2026", "2025-01-01", Lan);
        Assert.Equal(Id(5), (await lib.Finder().FindAsync(Bare(), CancellationToken.None))?.Row.Id);
    }

    [Fact]
    public async Task No_internet_is_not_no_driver()
    {
        var finder = new PcPartFinder(19044, 1 << 30, (_, _, _) => throw new HttpRequestException("no such host"), (_, _) => Task.FromResult<CatalogDetail?>(null));
        await Assert.ThrowsAsync<HttpRequestException>(() => finder.FindAsync(Bare(), CancellationToken.None));
    }

    [Fact]
    public void This_windows_own_word_is_searched_first()
    {
        Assert.Equal(["Vibranium", "1903", "1809"], WindowsFit.Words(19044));
        Assert.Equal(["25H2", "24H2", "22H2"], WindowsFit.Words(26200).Take(3));
        Assert.Equal(["25H2", "24H2", "22H2"], WindowsFit.Words(26300).Take(3));      // 26H2
    }

    // ---------- one list from both sources ----------

    private static PcDriverUpdate U(DriverSource source, string version, string date, string cls = "Net", string part = "A", string hw = Lan, int code = 0, bool generic = false,
        string current = "1.0.0.0", string? currentDate = "2019-01-01") =>
        new("x", version, "t " + version, cls, "Realtek", hw, DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), version, 1, "LAN", current,
            currentDate is null ? null : DateTime.Parse(currentDate, System.Globalization.CultureInfo.InvariantCulture), "oem1.inf", source, code, generic, [part]);

    [Fact]
    public void Of_two_offers_for_one_device_the_newer_stays_and_windows_updates_when_equal()
    {
        var wu = U(DriverSource.WindowsUpdate, "2.0.0.0", "2022-01-01");
        Assert.Equal("2.0.0.0", Assert.Single(PcDrivers.Merge([wu], [U(DriverSource.Catalog, "2.0.0.0", "2022-01-01")])).NewVersion);
        Assert.Equal(DriverSource.WindowsUpdate, PcDrivers.Merge([wu], [U(DriverSource.Catalog, "2.0.0.0", "2021-12-31")])[0].Source);
        Assert.Equal(DriverSource.Catalog, Assert.Single(PcDrivers.Merge([wu], [U(DriverSource.Catalog, "3.0.0.0", "2023-01-01")])).Source);
        // another device, or firmware for the same one, is another matter
        Assert.Equal(2, PcDrivers.Merge([wu], [U(DriverSource.Catalog, "3.0.0.0", "2023-01-01", part: "B")]).Count);
        var both = PcDrivers.Merge([U(DriverSource.WindowsUpdate, "9.0", "2024-01-01", cls: "Firmware")], [U(DriverSource.Catalog, "3.0.0.0", "2023-01-01")]);
        Assert.Equal(["u1", "u2"], both.Select(u => u.Id));
        Assert.Equal([UpdateAdvice.Recommended, UpdateAdvice.Risky], both.Select(u => u.Advice));       // what is worth doing first
    }

    [Fact]
    public void The_advice_never_ticks_what_can_stop_the_shops_cables_or_the_pcs_start()
    {
        Assert.Equal(UpdateAdvice.Risky, U(DriverSource.WindowsUpdate, "3.8.43.0", "2024-05-29", cls: "Ports", hw: @"USB\VID_067B&PID_2303").Advice);
        Assert.Equal(UpdateAdvice.Risky, U(DriverSource.Catalog, "2.12.36.4", "2024-05-29", cls: "Ports", hw: @"USB\VID_0403&PID_6001").Advice);
        Assert.Contains("FTDI", U(DriverSource.Catalog, "2.12.36.4", "2024-05-29", cls: "Ports", hw: @"FTDIBUS\COMPORT&VID_0403&PID_6001").Why, StringComparison.Ordinal);
        Assert.Equal(UpdateAdvice.Risky, U(DriverSource.Catalog, "18.0", "2024-05-29", cls: "HDC").Advice);
        // but without any driver it needs one
        Assert.Equal(UpdateAdvice.Recommended, U(DriverSource.Catalog, "3.4", "2016-05-29", cls: "Ports", hw: @"USB\VID_067B&PID_2303", current: "", currentDate: null, code: 28).Advice);
        // a graphics card on Windows' general driver has no acceleration: that one is worth it
        Assert.Equal(UpdateAdvice.Recommended, U(DriverSource.Catalog, "31.0", "2024-05-29", cls: "Display", generic: true, currentDate: "2006-06-21").Advice);
        Assert.Equal(UpdateAdvice.Optional, U(DriverSource.Catalog, "31.0", "2024-05-29", cls: "Display").Advice);
        Assert.Equal(UpdateAdvice.Optional, U(DriverSource.Catalog, "6.0.1", "2024-05-29", cls: "MEDIA", generic: true, currentDate: "2006-06-21").Advice);
        Assert.Equal(UpdateAdvice.Recommended, U(DriverSource.Catalog, "1.0", "2015-05-29", code: 10).Advice);
    }
}
