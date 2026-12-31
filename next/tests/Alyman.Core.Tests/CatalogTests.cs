using Alyman.Core.Drivers;

namespace Alyman.Core.Tests;

public sealed class CatalogTests
{
    private const int Win10 = 19044, Win11 = 26100;

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void Real_search_page_is_read()
    {
        var rows = DriverCatalog.ParseSearch(Fixture("catalog-mtk.html"));
        Assert.Equal(3, rows.Count);
        var r = rows[0];
        Assert.Equal("5ba7efdd-7006-4d98-80f7-af875a694d00", r.Id);
        Assert.Equal("MediaTek Inc. - Other hardware - MediaTek PreLoader USB VCOM (Android)", r.Title);
        Assert.Equal("Windows 7, Windows 8.1 Drivers", r.Products);
        Assert.Equal("Drivers (Other Hardware)", r.Classification);
        Assert.Equal(new DateTime(2016, 1, 21), r.Date);
        Assert.Equal(8907178, r.Bytes);
    }

    [Fact]
    public void A_windows_10_package_beats_windows_7_ones()
    {
        var rows = DriverCatalog.ParseSearch(Fixture("catalog-mtk.html"));
        var only = Assert.Single(DriverCatalog.Rank(rows, "USB\\VID_0E8D&PID_2000", Win10));
        Assert.StartsWith("Windows 10 and later", only.Products, StringComparison.Ordinal);
        // with no Windows 10/11 package at all, the old ones are still offered
        var old = rows.Where(r => !r.Products.Contains("Windows 10", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, DriverCatalog.Rank(old, "USB\\VID_0E8D&PID_2000", Win10).Count);
    }

    [Fact]
    public void Modern_drivers_win_then_the_maker_then_newest()
    {
        var rows = DriverCatalog.ParseSearch(Fixture("catalog-qcom.html"));
        Assert.True(rows.Count >= 20);
        var ranked = DriverCatalog.Rank(rows, "USB\\VID_05C6&PID_9008", Win10);
        Assert.NotEmpty(ranked);
        Assert.All(ranked, r => Assert.Matches("Windows 1[01]|Windows - Client|Windows 8.1 and later", r.Products));
        // the ones made for this Windows come first, all of them
        int fits = ranked.Count(r => WindowsFit.MinBuild(r.Products) <= Win10);
        Assert.All(ranked.Take(fits), r => Assert.True(WindowsFit.MinBuild(r.Products) <= Win10));
        ranked = ranked.Take(fits).ToList();
        // inside each group (maker first, then the rest) dates never go up
        bool Maker(CatalogRow r) => r.Title.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase);
        var firstOther = ranked.ToList().FindIndex(r => !Maker(r));
        if (firstOther > 0) Assert.DoesNotContain(ranked.Skip(firstOther), Maker);
        foreach (var g in new[] { ranked.Where(Maker).ToList(), ranked.Where(r => !Maker(r)).ToList() })
            for (int i = 1; i < g.Count; i++) Assert.True((g[i - 1].Date ?? DateTime.MinValue) >= (g[i].Date ?? DateTime.MinValue));
    }

    [Fact]
    public void Rank_prefers_the_maker_and_drops_big_and_non_driver_rows()
    {
        var rows = new[]
        {
            new CatalogRow("a", "Telit Ports Driver", "Windows 11 Client, version 24H2 and later, Servicing Drivers", "Drivers (Ports)", new DateTime(2026, 2, 1), "1", 1000),
            new CatalogRow("b", "Qualcomm HS-USB QDLoader", "Windows 10 and later drivers", "Drivers (Ports)", new DateTime(2020, 1, 1), "2", 1000),
            new CatalogRow("c", "Qualcomm ARM64 driver", "Windows 11 Client, version 24H2 and later, Servicing Drivers", "Drivers (Ports)", new DateTime(2027, 1, 1), "3", 1000),
            new CatalogRow("d", "Qualcomm feature pack", "Windows 11 Client, version 24H2 and later, Servicing Drivers", "Updates", new DateTime(2027, 1, 1), "4", 1000),
            new CatalogRow("e", "Qualcomm huge suite", "Windows 11 Client, version 24H2 and later, Servicing Drivers", "Drivers (Other)", new DateTime(2027, 1, 1), "5", DriverCatalog.MaxBytes + 1),
        };
        Assert.Equal(["b", "a"], DriverCatalog.Rank(rows, "USB\\VID_05C6&PID_9008", Win11).Select(r => r.Id));
        Assert.Equal(["a", "b"], DriverCatalog.Rank(rows, "PCI\\VEN_8086&DEV_1234", Win11).Select(r => r.Id));   // no maker known: newest first
        // on Windows 10 the one made for it comes first, the Windows 11 one stays as a last chance (its INF decides)
        Assert.Equal(["b", "a"], DriverCatalog.Rank(rows, "PCI\\VEN_8086&DEV_1234", Win10).Select(r => r.Id));
    }

    [Fact]
    public void A_windows_10_pc_gets_the_windows_10_row_of_a_real_page_full_of_windows_11_ones()
    {
        const string q = @"PCI\VEN_10EC&DEV_8168";
        var first = DriverCatalog.ParseSearch(Fixture("catalog-realtek-net.html"));
        Assert.Equal(DriverCatalog.PageRows, first.Count);                    // a full page: the catalog has a thousand more
        var ranked = DriverCatalog.Rank(first, q, Win10);
        Assert.Contains("Vibranium", ranked[0].Products, StringComparison.Ordinal);
        Assert.True(WindowsFit.MinBuild(ranked[0].Products) <= Win10);
        Assert.Equal(ranked.Count, ranked.DistinctBy(r => (r.Title, r.Bytes, r.Date)).Count());

        // the same search with this Windows' own word finds a newer one that the first page never showed
        var both = DriverCatalog.ParseSearch(Fixture("catalog-realtek-net-vibranium.html")).Concat(first).DistinctBy(r => r.Id);
        var best = DriverCatalog.Rank(both, q, Win10)[0];
        Assert.Equal(("10.80.407.2026", new DateTime(2026, 4, 6)), (best.Version, best.Date!.Value));
        // and a Windows 11 PC is still given the ones for it
        Assert.All(DriverCatalog.Rank(first, q, Win11).Take(3), r => Assert.True(WindowsFit.MinBuild(r.Products) <= Win11));
    }

    [Theory]
    [InlineData("Windows 11 Client, version 24H2 and later, Servicing Drivers, Windows 11 Client, version 24H2 and later, Upgrade & Servicing Drivers", 26100)]
    [InlineData("Windows - Client, version 21H2 and later, Servicing Drivers", 22000)]
    [InlineData("Windows 10, Vibranium and later, Servicing Drivers, Windows 10 S, Vibranium and later, Servicing Drivers", 19041)]
    [InlineData("Windows 10, version 1809 and later, Servicing Drivers", 17763)]
    [InlineData("Windows 10 Fall Creators Update and Later Servicing Drivers", 16299)]
    [InlineData("Windows 10 Creators Update and Later Servicing Drivers", 15063)]
    [InlineData("Windows 10 and later drivers, Windows 10 Creators Update and Later Servicing Drivers", 10240)]
    [InlineData("Windows 7, Windows 8, Windows 8.1 and later drivers", 9600)]
    [InlineData("Windows 7, Windows 8.1 Drivers", null)]
    [InlineData("Windows 11 Client, version 26H2 and later, Servicing Drivers", 26300)]
    [InlineData("Windows Server Drivers", null)]
    [InlineData("", null)]
    public void Product_names_give_the_first_windows_they_are_for(string products, int? build) => Assert.Equal(build, WindowsFit.MinBuild(products));

    [Theory]
    [InlineData(19044, "Vibranium"), InlineData(19045, "Vibranium"), InlineData(22000, "21H2"), InlineData(22631, "22H2"), InlineData(26100, "24H2"), InlineData(26200, "25H2"), InlineData(26300, "25H2"), InlineData(28000, "26H1"), InlineData(10240, "")]
    public void Each_windows_has_its_word(int build, string word) => Assert.Equal(word, WindowsFit.Word(build));

    private const string TwoWindows = """
        [Version]
        Signature = "$Windows NT$"
        [Manufacturer]
        %Mfg% = Models, NTamd64.10.0...19041, NTamd64.10.0...22000 , NTarm64.10.0   ; two lists
        [Models.NTamd64.10.0...19041]
        %A% = Inst, PCI\VEN_10EC&DEV_8168
        [Models.NTamd64.10.0...22000]
        %A% = Inst, PCI\VEN_10EC&DEV_8125
        [Models.NTarm64.10.0]
        %A% = Inst, PCI\VEN_10EC&DEV_8111
        """;

    [Theory]
    [InlineData(@"PCI\VEN_10EC&DEV_8168", 19044, true)]
    [InlineData(@"PCI\VEN_10EC&DEV_8168", 26100, false)]     // Windows 11 reads its own list only, and it is not in it
    [InlineData(@"PCI\VEN_10EC&DEV_8125", 26100, true)]
    [InlineData(@"PCI\VEN_10EC&DEV_8125", 19044, false)]     // made for Windows 11 only
    [InlineData(@"PCI\VEN_10EC&DEV_8168", 17763, false)]     // older than both
    [InlineData(@"PCI\VEN_10EC&DEV_8111", 26100, false)]     // ARM only
    [InlineData(@"PCI\VEN_10EC&DEV_9999", 19044, true)]      // the INF does not name it: not judged here
    public void An_inf_fits_only_through_the_list_windows_reads(string id, int build, bool fits) => Assert.Equal(fits, WindowsFit.InfFits(TwoWindows, [id], build));

    [Theory]
    [InlineData("[Manufacturer]\n%M% = Dev,NTx86,NTamd64\n[Dev.NTamd64]\n%D% = I, USB\\VID_2207&PID_350B", true)]
    [InlineData("[Manufacturer]\n%M% = Dev,NTx86,NTAMD64.6.1\n[Dev.NTamd64.6.1]\n%D% = I, USB\\VID_2207&PID_350B", true)]
    [InlineData("[Manufacturer]\n%M% = Dev,NTamd64.10.0.3\n[Dev.NTamd64.10.0.3]\n%D% = I, USB\\VID_2207&PID_350B", false)]   // servers only
    [InlineData("[Manufacturer]\n%M% = Dev,NTx86\n[Dev.NTx86]\n%D% = I, USB\\VID_2207&PID_350B", false)]
    [InlineData("[Manufacturer]\n%M% = Dev\n[Dev]\n%D% = I, USB\\VID_2207&PID_350B", true)]
    [InlineData("nothing like an inf", true)]
    public void Other_ways_infs_name_their_windows(string inf, bool fits) => Assert.Equal(fits, WindowsFit.InfFits(inf, [@"USB\VID_2207&PID_350B"], Win10));

    [Fact]
    public void Real_download_dialog_gives_the_cab_and_its_sha1()
    {
        var files = DriverCatalog.ParseDownload(Fixture("catalog-download.html"));
        var f = Assert.Single(files);
        Assert.Equal("catalog.s.download.windowsupdate.com", f.Url.Host);
        Assert.Equal("17e56bbd9fe9351b9477154c0414ce86e21a42bb", Convert.ToHexString(f.Sha1).ToLowerInvariant());
    }

    [Theory]
    [InlineData("https://catalog.s.download.windowsupdate.com/c/x.cab", true)]
    [InlineData("https://download.windowsupdate.com/x.CAB", true)]
    [InlineData("https://download.microsoft.com/a/b.cab", true)]
    [InlineData("http://download.windowsupdate.com/x.cab", false)]          // not https
    [InlineData("https://download.windowsupdate.com/x.exe", false)]         // not a cab
    [InlineData("https://downloadXwindowsupdate.com/x.cab", false)]         // look-alike host
    [InlineData("https://evil-download.windowsupdate.com.evil.net/x.cab", false)]
    [InlineData("https://fakedownload.windowsupdate.com.example/x.cab", false)]
    [InlineData("https://download.windowsupdate.com:8443/x.cab", false)]    // odd port
    [InlineData("https://user@download.windowsupdate.com/x.cab", false)]
    public void Only_microsoft_https_cabs_are_trusted(string url, bool ok) => Assert.Equal(ok, DriverCatalog.IsTrustedDownload(new Uri(url)));

    [Fact]
    public void Download_entries_without_a_good_digest_are_dropped()
    {
        string html = "files[0].url = 'https://download.windowsupdate.com/a.cab';\nfiles[1].url = 'https://download.windowsupdate.com/b.cab';\n"
            + "files[1].digest = 'not base64!';\nfiles[2].url = 'https://evil.com/c.cab';\nfiles[2].digest = 'F+VrvZ/pNRuUdxVMBBTOhuIaQrs=';\n"
            + "files[3].url = 'https://download.microsoft.com/d.cab';\nfiles[3].digest = 'F+VrvZ/pNRuUdxVMBBTOhuIaQrs=';";
        var f = Assert.Single(DriverCatalog.ParseDownload(html));
        Assert.Equal("/d.cab", f.Url.AbsolutePath);
    }

    [Fact]
    public void The_library_is_not_asked_what_it_cannot_answer() =>
        Assert.Equal([@"USB\VID_12D1&PID_3609"], DriverCatalog.Queries([@"BTHENUM\{0000110b-0000-1000-8000-00805f9b34fb}_VID&0001", @"VMBUS\{c376c1c3-d276-48d2-90a9-c04748072c60}", @"USB\VID_12D1&PID_3609"]));

    [Fact]
    public void Queries_strip_revision_and_add_short_forms()
    {
        Assert.Equal(["USB\\VID_0E8D&PID_2000&MI_02", "USB\\VID_0E8D&PID_2000", "PCI\\VEN_8086&DEV_A0E8&SUBSYS_00", "PCI\\VEN_8086&DEV_A0E8"],
            DriverCatalog.Queries(["USB\\VID_0E8D&PID_2000&REV_0100&MI_02", "USB\\Class_02", "USB\\COMPOSITE", "PCI\\VEN_8086&DEV_A0E8&SUBSYS_00&REV_20", "ACPI\\X"]));
    }

    [Fact]
    public void Download_form_needs_a_real_update_id()
    {
        Assert.Contains("5ba7efdd-7006-4d98-80f7-af875a694d00", DriverCatalog.DownloadForm("5ba7efdd-7006-4d98-80f7-af875a694d00"), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => DriverCatalog.DownloadForm("x\"&a=b"));
    }

    [Fact]
    public void Inf_catalogs_are_bare_cat_names()
    {
        // a 64-bit Windows looks at its own catalog only; the 32-bit one beside it is often missing or not Microsoft's
        Assert.Equal(["usbvcom64.cat"], DriverCatalog.InfCatalogs("[Version]\nCatalogFile = usbvcom.cat\nCatalogFile.NTamd64=\"usbvcom64.cat\" ; x64\n"));
        Assert.Equal(["usbvcom64.cat"], DriverCatalog.InfCatalogs("[Version]\nCatalogFile.ntamd64=usbvcom64.cat\nCatalogFile.ntx86 = usbvcom.cat\n"));
        Assert.Equal(["a.cat"], DriverCatalog.InfCatalogs("[Version]\r\n  CatalogFile.NT = a.cat\r\nCatalogFile.NTx86 = b.cat\r\nCatalogFile = c.cat\r\n"));
        Assert.Equal(["c.cat"], DriverCatalog.InfCatalogs("[Version]\r\nCatalogFile.NTx86 = b.cat\r\nCatalogFile = c.cat\r\n"));
        Assert.Empty(DriverCatalog.InfCatalogs("[Version]\nCatalogFile.NTx86 = b.cat\n"));
        Assert.Empty(DriverCatalog.InfCatalogs("[Version]\nCatalogFile=good.cat\nCatalogFile.NTamd64=..\\evil.cat\n"));
        Assert.Empty(DriverCatalog.InfCatalogs("[Version]\nCatalogFile=other.txt\n"));
    }

    [Theory]
    [InlineData("CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", true)]
    [InlineData("CN=Microsoft Windows, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", true)]
    [InlineData("CN=Microsoft Windows Hardware Compatibility Publisher, O=Evil Corp", false)]
    [InlineData("CN=MediaTek Inc., O=MediaTek Inc.", false)]
    [InlineData(null, false)]
    public void Only_microsoft_whql_signers(string? subject, bool ok) => Assert.Equal(ok, DriverCatalog.IsMicrosoftSigner(subject));

    [Fact]
    public void Folder_tag_is_safe()
    {
        Assert.Equal("USB_VID_0E8D_PID_2000", DriverCatalog.FolderTag("USB\\VID_0E8D&PID_2000"));
        Assert.Equal("device", DriverCatalog.FolderTag("\\..\\"));
    }
}
