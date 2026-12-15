using Alyman.Core.Drivers;

namespace Alyman.Core.Tests;

public sealed class CleanerTests
{
    private const string Ports = "{4d36e978-e325-11ce-bfc1-08002be10318}";
    private const string Display = "{4d36e968-e325-11ce-bfc1-08002be10318}";

    private static CleanPackage P(string pub, string date, string ver, string[] ids, bool live = false, string cls = Ports, string orig = "qcser.inf") =>
        new(pub, orig, "Qualcomm Incorporated", cls, DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), Version.Parse(ver), ids, live);

    [Fact]
    public void Parses_an_INF()
    {
        const string inf = """
            [Version]
            Signature="$WINDOWS NT$"
            Class=Ports
            ClassGuid={4D36E978-E325-11CE-BFC1-08002BE10318}
            DriverVer=04/10/2014,2.1.1.2 ; old build
            [Models.NTamd64]
            %QDLoader% = QportInstall, USB\VID_05C6&PID_9008
            %Diag%     = QportInstall, USB\VID_05C6&PID_9091&MI_00 ; diag
            ;%Off%     = QportInstall, USB\VID_05C6&PID_FFFF
            [Service]
            ServiceBinary = %12%\qcusbser.sys
            [Strings]
            QDLoader = "Qualcomm HS-USB QDLoader 9008 USB\VID_0000&PID_0000"
            """;
        var i = DriverCleaner.ParseInf(inf);
        Assert.Equal(Ports, i.ClassGuid);
        Assert.Equal(new DateTime(2014, 4, 10), i.Date);
        Assert.Equal(new Version(2, 1, 1, 2), i.Version);
        Assert.Equal([@"usb\vid_05c6&pid_9008", @"usb\vid_05c6&pid_9091&mi_00"], i.HardwareIds);   // not the commented one, not [Strings]
        Assert.Equal([@"%12%\qcusbser.sys"], i.ServiceBinaries);
    }

    [Fact]
    public void An_older_copy_goes_only_when_the_newest_covers_it()
    {
        var drops = DriverCleaner.Plan(
        [
            P("oem30.inf", "2020-01-01", "2.1.2.2", [@"usb\a", @"usb\b", @"usb\c"]),
            P("oem10.inf", "2014-04-10", "2.1.1.2", [@"usb\a", @"usb\b"]),          // covered → goes
            P("oem11.inf", "2015-05-05", "2.1.1.5", [@"usb\a", @"usb\z"]),          // serves usb\z the newest does not → stays
            P("oem12.inf", "2013-01-01", "2.0.0.0", []),                             // could not read its devices → stays
            P("oem13.inf", "2012-01-01", "1.0.0.0", [@"usb\a"], live: true),         // in use → stays
        ]);
        var d = Assert.Single(drops);
        Assert.Equal("oem10.inf", d.Package.Published);
        Assert.Equal("oem30.inf", d.KeptInstead.Published);
    }

    [Fact]
    public void Newest_wins_by_date_then_version_and_is_never_dropped()
    {
        var drops = DriverCleaner.Plan(
        [
            P("oem1.inf", "2020-01-01", "1.0.0.0", [@"usb\a"]),
            P("oem2.inf", "2020-01-01", "1.5.0.0", [@"usb\a"]),
        ]);
        Assert.Equal("oem1.inf", Assert.Single(drops).Package.Published);
        Assert.Empty(DriverCleaner.Plan([P("oem1.inf", "2020-01-01", "1.0.0.0", [@"usb\a"])]));
    }

    [Fact]
    public void Only_phone_classes_and_only_the_same_family()
    {
        Assert.Empty(DriverCleaner.Plan(
        [
            P("oem1.inf", "2020-01-01", "2.0.0.0", [@"pci\gpu"], cls: Display, orig: "gpu.inf"),
            P("oem2.inf", "2010-01-01", "1.0.0.0", [@"pci\gpu"], cls: Display, orig: "gpu.inf"),   // a graphics driver: never looked at
        ]));
        Assert.Empty(DriverCleaner.Plan(
        [
            P("oem1.inf", "2020-01-01", "2.0.0.0", [@"usb\a"], orig: "a.inf"),
            P("oem2.inf", "2010-01-01", "1.0.0.0", [@"usb\a"], orig: "b.inf"),                     // a different driver serving the same ID
        ]));
    }

    [Fact]
    public void Reads_disconnected_devices_on_any_language()
    {
        string[] lines =
        [
            "Microsoft PnP Utility", "",
            "Kennung der Instanz:    USB\\VID_0E8D&PID_2000\\5&1A2B&0&3",
            "Gerätebeschreibung:     MediaTek PreLoader USB VCOM (Android)",
            "Klassenname:            Ports",
            "Klassen-GUID:           {4d36e978-e325-11ce-bfc1-08002be10318}",
            "Status:                 Getrennt", "",
            "Kennung der Instanz:    ROOT\\SYSTEM\\0001",
            "Klassen-GUID:           {4d36e97d-e325-11ce-bfc1-08002be10318}", "",
        ];
        var g = DriverCleaner.ParseDisconnected(lines);
        Assert.Equal(2, g.Count);
        Assert.Equal(new GhostDevice(@"USB\VID_0E8D&PID_2000\5&1A2B&0&3", Ports), g[0]);
        Assert.True(DriverCleaner.IsGhostToClean(g[0]));
        Assert.False(DriverCleaner.IsGhostToClean(g[1]));                                             // software-made
        Assert.False(DriverCleaner.IsGhostToClean(new(@"USB\VID_046D&PID_C52B\1", "{36fc9e60-c465-11cf-8056-444553540000}")));  // a mouse receiver
        Assert.True(DriverCleaner.IsGhostToClean(new(@"USB\VID_04E8&PID_6860\R58M", "{36fc9e60-c465-11cf-8056-444553540000}")));
    }

    [Theory]
    [InlineData(@"%12%\qcusbser.sys", @"C:\Windows\System32\drivers\qcusbser.sys")]
    [InlineData(@"%11%\x.dll", @"C:\Windows\System32\x.dll")]
    [InlineData(@"%10%\inf\y.sys", @"C:\Windows\inf\y.sys")]
    [InlineData(@"%13%\z.sys", null)]                 // a DIRID not resolved: never guess
    [InlineData(@"%12%\%Name%.sys", null)]
    public void Resolves_only_known_dirids(string bin, string? want) => Assert.Equal(want, DriverCleaner.ResolveBinary(bin, @"C:\Windows\"));

    [Theory]
    [InlineData("qcser.inf", "qcser.inf_*")]
    [InlineData("ssudmdm.inf", "ssudmdm.inf_*")]
    [InlineData(@"C:\Drivers\cdc-acm.inf", "cdc-acm.inf_*")]
    public void A_package_is_found_in_the_driver_store_under_its_whole_inf_name(string inf, string pattern)
    {
        Assert.Equal(pattern, DriverCleaner.RepositoryPattern(inf));
        // the folder Windows really makes for it matches; the old "name_*" guess did not
        string folder = inf[(inf.LastIndexOf('\\') + 1)..] + "_amd64_0123456789abcdef";
        Assert.True(System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, folder));
    }
}
