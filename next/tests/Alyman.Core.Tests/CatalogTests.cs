using Alyman.Core.Drivers;

namespace Alyman.Core.Tests;

public sealed class CatalogTests
{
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
        var only = Assert.Single(DriverCatalog.Rank(rows, "USB\\VID_0E8D&PID_2000"));
        Assert.StartsWith("Windows 10 and later", only.Products, StringComparison.Ordinal);
        // with no Windows 10/11 package at all, the old ones are still offered
        var old = rows.Where(r => !r.Products.Contains("Windows 10", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, DriverCatalog.Rank(old, "USB\\VID_0E8D&PID_2000").Count);
    }

    [Fact]
    public void Modern_drivers_win_then_the_maker_then_newest()
    {
        var rows = DriverCatalog.ParseSearch(Fixture("catalog-qcom.html"));
        Assert.True(rows.Count >= 20);
        var ranked = DriverCatalog.Rank(rows, "USB\\VID_05C6&PID_9008");
        Assert.NotEmpty(ranked);
        Assert.All(ranked, r => Assert.Matches("Windows 1[01]|Windows 11", r.Products));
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
            new CatalogRow("a", "Telit Ports Driver", "Windows 11 Client", "Drivers (Ports)", new DateTime(2026, 2, 1), "1", 1000),
            new CatalogRow("b", "Qualcomm HS-USB QDLoader", "Windows 10 and later drivers", "Drivers (Ports)", new DateTime(2020, 1, 1), "2", 1000),
            new CatalogRow("c", "Qualcomm ARM64 driver", "Windows 11 Client", "Drivers (Ports)", new DateTime(2027, 1, 1), "3", 1000),
            new CatalogRow("d", "Qualcomm feature pack", "Windows 11 Client", "Updates", new DateTime(2027, 1, 1), "4", 1000),
            new CatalogRow("e", "Qualcomm huge suite", "Windows 11 Client", "Drivers (Other)", new DateTime(2027, 1, 1), "5", DriverCatalog.MaxBytes + 1),
        };
        Assert.Equal(["b", "a"], DriverCatalog.Rank(rows, "USB\\VID_05C6&PID_9008").Select(r => r.Id));
        Assert.Equal(["a", "b"], DriverCatalog.Rank(rows, "PCI\\VEN_8086&DEV_1234").Select(r => r.Id));   // no maker known: newest first
    }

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
        string inf = "[Version]\nCatalogFile = usbvcom.cat\nCatalogFile.NTamd64=\"usbvcom64.cat\" ; x64\nCatalogFile.x=..\\evil.cat\nCatalogFile.y=other.txt\n";
        Assert.Equal(["usbvcom.cat", "usbvcom64.cat"], DriverCatalog.InfCatalogs(inf));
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
