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
    public void Only_phones_are_forgotten_never_the_PCs_own_devices()
    {
        Assert.True(DriverCleaner.IsGhostToClean(new(@"USB\VID_0E8D&PID_2000\5&1A2B&0&3", Ports)));
        Assert.False(DriverCleaner.IsGhostToClean(new(@"ROOT\SYSTEM\0001", "{4d36e97d-e325-11ce-bfc1-08002be10318}")));             // software-made
        Assert.False(DriverCleaner.IsGhostToClean(new(@"USB\VID_046D&PID_C52B\1", "{36fc9e60-c465-11cf-8056-444553540000}")));  // a mouse receiver
        Assert.True(DriverCleaner.IsGhostToClean(new(@"USB\VID_04E8&PID_6860\R58M", "{36fc9e60-c465-11cf-8056-444553540000}")));
    }

    [Fact]
    public void An_INF_says_its_maker_and_class_in_plain_words()
    {
        const string inf = """
            [Version]
            Class = WPD
            Provider = %ProviderName%
            DriverVer = 05/06/2021,2.17.16.0
            [Models]
            Provider = USB\VID_04E8&PID_6860
            [Strings]
            ; ProviderName = "nobody"
            Other = "a ; b"
            ProviderName = "SAMSUNG Electronics Co., Ltd. " ; the maker
            [Strings.0407]
            ProviderName = "SAMSUNG Deutsch"
            """;
        var i = DriverCleaner.ParseInf(inf);
        Assert.Equal(("SAMSUNG Electronics Co., Ltd.", "WPD", "2.17.16.0"), (i.Provider, i.ClassName, i.VersionText));
        Assert.Equal([@"usb\vid_04e8&pid_6860"], i.HardwareIds);
        Assert.Equal("Acme; \"Ltd\"", DriverCleaner.ParseInf("[version]\nprovider=%P%\n[strings]\nP=\"Acme; \"\"Ltd\"\"\"\n").Provider);
        Assert.Equal("Acme", DriverCleaner.ParseInf("[Version]\r\nProvider=\"Acme\"\r\n").Provider);
        Assert.Equal("%Lost%", DriverCleaner.ParseInf("[Version]\nProvider=%Lost%\n").Provider);              // named nowhere: as it stands
    }

    [Fact]
    public void A_driver_with_thousands_of_IDs_is_read_at_once()
    {
        var sb = new System.Text.StringBuilder("[Version]\nClassGuid={4d36e968-e325-11ce-bfc1-08002be10318}\n[Models]\n");
        for (int n = 0; n < 30000; n++) sb.Append("%a% = i, PCI\\VEN_10DE&DEV_").Append((n % 0xffff).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)).Append("&SUBSYS_00001043\n");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(30000, DriverCleaner.ParseInf(sb.ToString()).HardwareIds.Count);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), clock.Elapsed.ToString());        // comparing each with all took a minute
    }

    [Theory]
    [InlineData(@"%12%\qcusbser.sys", @"C:\Windows\System32\drivers\qcusbser.sys")]
    [InlineData(@"%11%\x.dll", @"C:\Windows\System32\x.dll")]
    [InlineData(@"%10%\inf\y.sys", @"C:\Windows\inf\y.sys")]
    [InlineData(@"%13%\z.sys", null)]                 // a DIRID not resolved: never guess
    [InlineData(@"%12%\%Name%.sys", null)]
    public void Resolves_only_known_dirids(string bin, string? want) => Assert.Equal(want, DriverCleaner.ResolveBinary(bin, @"C:\Windows\"));
}
