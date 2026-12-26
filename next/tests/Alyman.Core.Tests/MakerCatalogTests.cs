using System.Text;
using Alyman.Core.Drivers;
using Alyman.Core.Makers;
using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

/// <summary>What Dell, HP and Lenovo publish for a model: which PC this is, what its list says, and which package and which driver in it is for a part.</summary>
public sealed class MakerCatalogTests
{
    private static MemoryStream Xml(string s) => new(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(s)).ToArray());
    private static string S(char c, int n = 64) => new(c, n);

    private static PcPart Part(string name, int code, params string[] ids) => new(ids[0] + @"\3&1", name, "", "", ids, code, "", "", "", null, "");
    private static PcPart Pci(string name, string chip, string subsys, string rev, string cc = "") =>
        Part(name, 28, [@"PCI\" + chip + "&SUBSYS_" + subsys + "&REV_" + rev, @"PCI\" + chip + "&SUBSYS_" + subsys, @"PCI\" + chip + "&REV_" + rev, @"PCI\" + chip, .. cc.Length > 0 ? [@"PCI\" + chip + "&CC_" + cc + "00"] : Array.Empty<string>()]);

    // ---------- which PC ----------

    [Theory]
    [InlineData("Dell Inc.", "Latitude 5490", "0816", "0T3Y1K", PcMaker.Dell, "0816")]
    [InlineData("Dell Inc.", "Latitude E6430", "", "0CPWYR", PcMaker.Dell, "")]
    [InlineData("Dell Inc.", "OptiPlex 790", "To be filled by O.E.M.", "0HY9JP", PcMaker.Dell, "")]
    [InlineData("Alienware", "Alienware m15 R6", "0a5d", "", PcMaker.Dell, "0A5D")]
    [InlineData("HP", "HP ProBook 450 G7", "8VU56EA#ABV", "8723", PcMaker.Hp, "8723")]
    [InlineData("Hewlett-Packard", "HP EliteBook 840 G1", "D1F44AV", "198f", PcMaker.Hp, "198F")]
    [InlineData("LENOVO", "20L5CTO1WW", "LENOVO_MT_20L5_BU_Think_FM_ThinkPad T480", "20L5CTO1WW", PcMaker.Lenovo, "20L5")]
    [InlineData("LENOVO", "81WB", "LENOVO_MT_81WB_BU_idea_FM_IdeaPad 3 15IIL05", "LNVNB161216", PcMaker.Lenovo, "81WB")]
    [InlineData("LENOVO", "10MRS0AB00", "", "", PcMaker.Lenovo, "10MR")]
    [InlineData("HP", "OMEN", "", "To be filled", PcMaker.None, "")]
    [InlineData("LENOVO", "INVALID", "", "", PcMaker.None, "")]
    [InlineData("Gigabyte Technology Co., Ltd.", "B450M DS3H", "Default string", "B450M DS3H-CF", PcMaker.None, "")]
    [InlineData("ASUSTeK COMPUTER INC.", "VivoBook", "8723", "8723", PcMaker.None, "")]
    [InlineData(null, null, null, null, PcMaker.None, "")]
    public void The_model_is_read_from_what_the_bios_says(string? maker, string? product, string? sku, string? board, PcMaker expected, string code)
    {
        var m = PcModels.Read(maker, product, sku, board);
        Assert.Equal((expected, code), (m.Maker, m.Code));
    }

    // ---------- Dell ----------

    private static string DellIndex() => "<ManifestIndex xmlns=\"openmanage/cm/dm\">" + string.Concat(new[]
    {
        ("Latitude", "0816", "5490", "F1/Latitude_0816.cab", 'a'), ("Latitude", "0534", "E6430,E6430 ATG", "F1/Latitude_0534.cab", 'b'), ("Latitude", "057D", "E6430s", "F1/Latitude_057D.cab", 'c'),
        ("Inspiron", "0601", "15", "F1/Inspiron_0601.cab", 'd'), ("Inspiron", "0602", "15", "F1/Inspiron_0602.cab", 'e'),
    }.Select(m => $"""
        <GroupManifest><SupportedSystems><Brand key="1" prefix="L"><Display lang="en"><![CDATA[{m.Item1}]]></Display>
        <Model systemID="{m.Item2}" systemIDType="BIOS"><Display lang="en"><![CDATA[{m.Item3}]]></Display></Model></Brand></SupportedSystems>
        <ManifestInformation version="26.11.01" path="{m.Item4}"><Cryptography><Hash algorithm="SHA1">00</Hash><Hash algorithm="SHA256">{S(m.Item5).ToUpperInvariant()}</Hash></Cryptography></ManifestInformation></GroupManifest>
        """)) + "</ManifestIndex>";

    [Theory]
    [InlineData("0816", "Latitude 5490", "Latitude_0816")]
    [InlineData("", "Latitude E6430", "Latitude_0534")]
    [InlineData("", "Latitude E6430 ATG", "Latitude_0534")]
    [InlineData("", "Latitude E6430s", "Latitude_057D")]
    [InlineData("", "Inspiron 15", null)]             // two models of that name: never guessed
    [InlineData("0999", "Latitude 5490", null)]       // the number is known and not listed: the name does not count
    [InlineData("", "", null)]
    public void Dells_list_of_a_model_is_found_by_its_number_or_its_only_name(string code, string name, string? file)
    {
        var at = DellCatalog.ListOf(Xml(DellIndex()), new PcModel(PcMaker.Dell, code, name));
        Assert.Equal(file is null ? null : "https://downloads.dell.com/F1/" + file + ".cab", at?.Url.AbsoluteUri);
        if (at is not null) Assert.Equal(64, at.Value.Sha256.Length);
    }

    private static string Dell(string id, string devices, string type = "DRVR", string os = "<OperatingSystem osArch=\"x64\" majorVersion=\"10\" minorVersion=\"0\"><Display><![CDATA[Windows 10]]></Display></OperatingSystem>",
        string path = "F2/x.EXE", string date = "2022-04-01T10:00:00+00:00", string category = "Network", string size = "1000") => $"""
        <SoftwareComponent releaseID="{id}" vendorVersion="1.2, A03" dateTime="{date}" path="{path}" size="{size}"><Name><Display lang="en"><![CDATA[{id} Driver]]></Display></Name>
        <ComponentType value="{type}"/><Category value="NI"><Display lang="en"><![CDATA[{category}]]></Display></Category><SupportedDevices><Device componentID="1">{devices}</Device></SupportedDevices>
        <SupportedOperatingSystems>{os}</SupportedOperatingSystems><Cryptography><Hash algorithm="SHA256">{S('A')}</Hash></Cryptography></SoftwareComponent>
        """;

    [Fact]
    public void Dells_packages_carry_their_devices_in_windows_own_words()
    {
        const string pci = "<PCIInfo deviceID=\"8168\" vendorID=\"10EC\" subDeviceID=\"0810\" subVendorID=\"1028\"/><PCIInfo deviceID=\"15BC\" vendorID=\"8086\" subDeviceID=\"\" subVendorID=\"\"/>";
        const string pnp = "<PnPInfo><PNPID><![CDATA[0BDA]]></PNPID><PnPProductID><![CDATA[8153]]></PnPProductID></PnPInfo><PnPInfo><ACPIID>INT</ACPIID><PnPProductID>33D5</PnPProductID></PnPInfo><PnPInfo><ACPIID>PNP</ACPIID><PnPProductID>0C09</PnPProductID></PnPInfo><PnPInfo><ACPIID>8087</ACPIID><PnPProductID>0AAA</PnPProductID></PnPInfo>";
        const string seven = "<OperatingSystem osArch=\"x64\" majorVersion=\"6\" minorVersion=\"1\"/>", both = "<OperatingSystem osArch=\"x64\" majorVersion=\"10\"><Display>Windows 10</Display></OperatingSystem><OperatingSystem osArch=\"x64\" majorVersion=\"10\"><Display>Windows 11</Display></OperatingSystem>";
        var all = DellCatalog.Packages(Xml("<Manifest xmlns=\"openmanage/cm/dm\">" + Dell("GOOD1", pci + pnp) + Dell("BOTH1", pci, os: both, category: "Chipset") + Dell("BIOS1", pci, type: "BIOS") + Dell("OLD01", pci, os: seven)
            + Dell("NODEV", "") + Dell("AWAY1", pci, path: "https://evil.example/x.exe") + Dell("PLAIN", pci, path: "http://downloads.dell.com/x.exe") + Dell("NOEXE", pci, path: "F2/x.zip") + Dell("SIZE0", pci, size: "0") + "</Manifest>"));
        Assert.Equal(["GOOD1", "BOTH1"], all.Select(p => p.Id));
        var p = all[0];
        Assert.Equal(("GOOD1 Driver", "Net", "1.2, A03", new DateTime(2022, 4, 1), "https://downloads.dell.com/F2/x.EXE", 1000L, S('a'), 10), (p.Title, p.Class, p.Version, p.Date, p.Url.AbsoluteUri, p.Bytes, p.Sum, p.ForWindows));
        Assert.Equal(["VEN_10EC&DEV_8168&SUBSYS_08101028", "VEN_10EC&DEV_8168&SUBSYS_10280810", "VEN_8086&DEV_15BC", "VID_0BDA&PID_8153", @"ACPI\INT33D5", @"ACPI\VEN_INT&DEV_33D5", @"ACPI\80870AAA", @"ACPI\VEN_8087&DEV_0AAA", "VID_8087&PID_0AAA"], p.Ids);
        Assert.Equal((0, "System"), (all[1].ForWindows, all[1].Class));
    }

    // ---------- HP ----------

    [Fact]
    public void Hps_lists_are_tried_from_this_windows_outwards()
    {
        static string Os(string build, string file, bool eleven, string arch = "64") => $"<OS><OSVersion>10.0</OSVersion><OSReleaseIdFilename>{file}</OSReleaseIdFilename><OSBuildId>{build}</OSBuildId><OSArchitecture>{arch}</OSArchitecture><IsWindows11>{(eleven ? "true" : "false")}</IsWindows11></OS>";
        string index = "<ImagePal><Platform><SystemID>8723</SystemID><ProductName>HP ProBook 450 G7</ProductName>" + Os("22631", "23H2", true) + Os("19043", "21H1", false) + Os("19045", "22H2", false) + Os("22000", "21H2", true)
            + Os("19044", "21H2", false) + Os("26100", "24H2", true, "ARM64") + "</Platform><Platform><SystemID>0000</SystemID>" + Os("19045", "22H2", false) + "</Platform></ImagePal>";
        static IEnumerable<string> Names(IReadOnlyList<Uri> l) => l.Select(u => Path.GetFileNameWithoutExtension(u.AbsolutePath)["8723_64_".Length..]);
        var model = new PcModel(PcMaker.Hp, "8723", "");
        Assert.Equal(["10.0.21h2", "10.0.21h1", "10.0.22h2", "11.0.21h2", "11.0.23h2"], Names(HpCatalog.ListsOf(Xml(index), model, 19044)));
        Assert.Equal(["11.0.23h2", "11.0.21h2", "10.0.22h2", "10.0.21h2", "10.0.21h1"], Names(HpCatalog.ListsOf(Xml(index), model, 26100)));
        Assert.Equal("https://hpia.hpcloud.hp.com/ref/8723/8723_64_10.0.21h2.cab", HpCatalog.ListsOf(Xml(index), model, 19044)[0].AbsoluteUri);
        Assert.Equal([10, 11], new[] { 0, 4 }.Select(i => HpCatalog.WindowsOf(HpCatalog.ListsOf(Xml(index), model, 19044)[i])));
        Assert.Empty(HpCatalog.ListsOf(Xml(index), model with { Code = "8A3E" }, 19044));      // a home model
    }

    [Fact]
    public void Hps_packages_get_their_devices_from_the_list_of_devices()
    {
        static string Update(string id, string category, string url = "ftp.hp.com/pub/softpaq/sp1/", string sum = "") =>
            $"<UpdateInfo><Id>{id}</Id><Name>{id} name</Name><Category>{category}</Category><Version>5.1</Version><DateReleased>2023-02-20</DateReleased><Url>{url}{id}.exe</Url><Size>2000</Size><SHA256>{(sum.Length > 0 ? sum : S('B'))}</SHA256></UpdateInfo>";
        string list = "<ImagePal><Devices><Device><DeviceId>PCI\\VEN_8086&amp;DEV_15BC</DeviceId><Solutions><UpdateInfo IdRef=\"sp1\"/><UpdateInfo IdRef=\"sp2\"/></Solutions></Device>"
            + "<Device><DeviceId>ACPI\\INTC1025</DeviceId><Solutions><UpdateInfo IdRef=\"sp1\"/><UpdateInfo IdRef=\"sp4\"/></Solutions></Device></Devices><Solutions>"
            + Update("sp1", "Driver - Network") + Update("sp2", "BIOS") + Update("sp3", "Driver - Audio") + Update("sp4", "Driver - Chipset", "https://hp.com.evil.example/") + "</Solutions></ImagePal>";
        var p = Assert.Single(HpCatalog.Packages(Xml(list), 10));
        Assert.Equal(("sp1", "sp1 name", "Net", "https://ftp.hp.com/pub/softpaq/sp1/sp1.exe", 10, new DateTime(2023, 2, 20)), (p.Id, p.Title, p.Class, p.Url.AbsoluteUri, p.ForWindows, p.Date));
        Assert.Equal([@"PCI\VEN_8086&DEV_15BC", @"ACPI\INTC1025"], p.Ids);
    }

    // ---------- Lenovo ----------

    [Fact]
    public void Lenovos_descriptions_say_what_a_package_is_for()
    {
        var model = new PcModel(PcMaker.Lenovo, "81WB", "81WB");
        Assert.Equal(["https://download.lenovo.com/catalog/81WB_Win10.xml", "https://download.lenovo.com/catalog/81WB_Win11.xml"], LenovoCatalog.ListsOf(model, 19044).Select(u => u.AbsoluteUri));
        Assert.Equal([11, 10], LenovoCatalog.ListsOf(model, 26100).Select(LenovoCatalog.WindowsOf));

        static string Row(string file, string category) => $"<package><location>https://download.lenovo.com/pccbbs/{file}</location><category>{category}</category><checksum type=\"SHA256\">{S('C')}</checksum></package>";
        var entries = LenovoCatalog.Entries(Xml("<packages count=\"4\">" + Row("a_2_.xml", "Networking LAN Ethernet") + Row("a_2_.xml", "Networking LAN Ethernet") + Row("bios.xml", "BIOS UEFI")
            + "<package><location>https://evil.example/x.xml</location><category>Audio</category><checksum type=\"SHA256\">" + S('C') + "</checksum></package><package><location>https://download.lenovo.com/n.xml</location></package></packages>"));
        var entry = Assert.Single(entries);
        Assert.Equal(S('c'), entry.Sha256);

        static string Description(string type = "2", string file = "a.exe", string crc = "") => $"""
            <Package id="a" version="9.1"><Title><Desc id="EN">LAN Driver - 10 [64]</Desc></Title><PackageType type="{type}"/><ReleaseDate>2020-03-18</ReleaseDate>
            <Files><Installer><File><Name>{file}</Name><CRC>{(crc.Length > 0 ? crc : S('D'))}</CRC><Size>3000</Size></File></Installer><External><File><Name>get.exe</Name><Size>1</Size></File></External></Files>
            <Dependencies><And><_PnPID><![CDATA[PCI\VEN_10EC&DEV_8168&SUBSYS_38BB17AA]]></_PnPID><Not><_PnPID><![CDATA[USB\VID_1234&PID_5678]]></_PnPID></Not></And></Dependencies>
            <DetectInstall><Not><_Driver><HardwareID><![CDATA[*LEN0268]]></HardwareID></_Driver></Not><_Driver><HardwareID><![CDATA[\VEN_ELAN&DEV_0633]]></HardwareID></_Driver><_PnPID>PCI\CC_0200</_PnPID></DetectInstall></Package>
            """;
        var p = LenovoCatalog.Package(Xml(Description()), entry, 10);
        Assert.NotNull(p);
        Assert.Equal(("a", "LAN Driver - 10 [64]", "Net", "9.1", "https://download.lenovo.com/pccbbs/a.exe", 3000L, S('d'), 10), (p.Id, p.Title, p.Class, p.Version, p.Url.AbsoluteUri, p.Bytes, p.Sum, p.ForWindows));
        // what it is not for, and what names a whole kind of device, does not count
        Assert.Equal([@"PCI\VEN_10EC&DEV_8168&SUBSYS_38BB17AA", @"ACPI\LEN0268", "VEN_ELAN&DEV_0633"], p.Ids);
        Assert.Equal(40, LenovoCatalog.Package(Xml(Description(crc: S('E', 40))), entry, 10)!.Sum.Length);      // before about 2019: SHA-1
        Assert.Null(LenovoCatalog.Package(Xml(Description(type: "3")), entry, 10));
        Assert.Null(LenovoCatalog.Package(Xml(Description(file: "../../x.exe")), entry, 10));
        Assert.Null(LenovoCatalog.Package(Xml(Description(crc: "123")), entry, 10));
    }

    [Fact]
    public void A_list_never_makes_the_program_read_anything_else()
    {
        string evil = "<!DOCTYPE p [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><packages><package><location>&x;</location></package></packages>";
        Assert.Throws<System.Xml.XmlException>(() => LenovoCatalog.Entries(Xml(evil)));
        Assert.True(MakerPackages.IsTrusted(PcMaker.Dell, new Uri("https://dl.dell.com/a.exe")));
        foreach (var bad in new[] { "http://dl.dell.com/a", "https://dell.com.evil.net/a", "https://notdell.com/a", "https://user@dell.com/a", "https://dell.com:8443/a", "https://download.lenovo.com/a" })
            Assert.False(MakerPackages.IsTrusted(PcMaker.Dell, new Uri(bad)), bad);
        Assert.False(MakerPackages.IsTrusted(PcMaker.None, new Uri("https://download.lenovo.com/a.exe")));
        Assert.False(MakerPackages.IsTrusted(PcMaker.Hp, null));
    }

    // ---------- which package ----------

    private static MakerPackage Pack(string id, string date, string ids, string cls = "Net", int windows = 0, string? title = null) =>
        new(PcMaker.Dell, id, title ?? id, cls, "1.0", DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), new Uri("https://dl.dell.com/" + id + ".exe"), 5 << 20, S('a'), ids.Split(' '), windows);

    [Fact]
    public void The_best_package_for_a_part_comes_first()
    {
        var lan = Pci("LAN", "VEN_10EC&DEV_8168", "08101028", "15", "0200");
        MakerPackage[] all =
        [
            Pack("chip-old", "2019-01-01", "VEN_10EC&DEV_8168"), Pack("chip-new", "2023-01-01", "VEN_10EC&DEV_8168"), Pack("board", "2020-01-01", "VEN_10EC&DEV_8168&SUBSYS_08101028"),
            Pack("eleven", "2025-01-01", "VEN_10EC&DEV_8168&SUBSYS_08101028", windows: 11), Pack("chipset", "2026-01-01", "VEN_10EC&DEV_8168&SUBSYS_08101028", cls: "System"),
            Pack("other", "2026-01-01", "VEN_10EC&DEV_816"), Pack("board2", "2026-01-01", "VEN_10EC&DEV_8168&SUBSYS_08111028"), Pack("tail", "2026-01-01", "EV_8168"),
        ];
        Assert.Equal(["board", "chip-new", "chip-old", "chipset", "eleven"], MakerPackages.For(lan, all, 19044).Select(p => p.Id));
        Assert.Equal("eleven", MakerPackages.For(lan, all, 26100)[0].Id);
        Assert.Empty(MakerPackages.For(Pci("none", "VEN_8086&DEV_A2BA", "50011458", "00"), all, 19044));
    }

    [Fact]
    public void After_a_try_the_next_one_is_chosen_by_what_it_showed()
    {
        var ranked = new[] { Pack("a3", "2023-01-01", "X", title: "A"), Pack("a2", "2022-01-01", "X", title: "A"), Pack("b1", "2021-01-01", "X", title: "B"), Pack("a1", "2020-01-01", "X", title: "A"), Pack("c", "2019-01-01", "X"), Pack("d", "2018-01-01", "X") };
        var t = new MakerTries(ranked);
        Assert.Equal(["a3", "a2", "b1", "a1"], new[] { t.Next(), t.Next(), t.Next(), t.Next() }.Select(p => p!.Id));      // named the part, for another Windows: its older brother may fit
        Assert.Null(t.Next());                                                                                            // four are enough
        t = new MakerTries(ranked);
        t.NotForPart(t.Next()!);
        Assert.Equal(["b1", "c", "d"], new[] { t.Next(), t.Next(), t.Next() }.Select(p => p!.Id));
        Assert.Null(t.Next());
    }

    [Fact]
    public void The_maker_is_asked_only_for_what_microsoft_has_nothing_for()
    {
        var lan = Pci("LAN", "VEN_10EC&DEV_8168", "08101028", "15");
        var me = Pci("ME", "VEN_8086&DEV_A2BA", "08101028", "00");
        var bus = Pci("SMBus", "VEN_8086&DEV_A2A3", "08101028", "00");
        var works = Pci("Audio", "VEN_8086&DEV_A2F0", "08101028", "00") with { Code = 0, Class = "MEDIA", Inf = "hdaudio.inf", Provider = "Microsoft", Version = "10.0.19041.1", Date = new DateTime(2006, 6, 21) };
        PcPart[] parts = [lan, me, bus, works];
        PcDriverUpdate Found(PcPart p, string cls) => new("", "1", "t", cls, "", "", null, "1", 1, p.Name, "", null, "", DriverSource.Catalog, 28, false, [p.InstanceId]);
        Assert.Equal(["ME", "SMBus", "Audio"], MakerPackages.Open(parts, [Found(lan, "Net")], general: true).Select(p => p.Name));
        Assert.Equal(["LAN", "ME", "SMBus"], MakerPackages.Open(parts, [Found(lan, "Extension")], general: false).Select(p => p.Name));      // an add-on is no driver

        MakerPackage[] all = [Pack("chipset", "2020-01-01", "VEN_8086&DEV_A2BA VEN_8086&DEV_A2A3", cls: "System"), Pack("sound", "2021-01-01", "VEN_8086&DEV_A2F0", cls: "MEDIA")];
        var offers = MakerPackages.Offers([me, bus, works], all, 19044);
        Assert.Equal(["SMBus  (+1)", "Audio"], offers.Select(o => o.Device));
        var first = offers[0];
        Assert.Equal((DriverSource.Maker, "Dell", "System", 28, UpdateAdvice.Recommended, 2), (first.Source, first.Manufacturer, first.Class, first.Code, first.Advice, first.Parts!.Count));
        Assert.Equal((UpdateAdvice.Optional, true), (offers[1].Advice, offers[1].Generic));
        // Windows' own driver that is newer than the package is left alone
        Assert.Empty(MakerPackages.Offers([works with { Date = new DateTime(2022, 1, 1) }], all, 19044));
        Assert.Equal(["LAN"], PcDrivers.LeftOut(parts, offers).Select(p => p.Name));
        Assert.Equal(["u1", "u2"], PcDrivers.Sorted(offers).Select(o => o.Id));
    }

    // ---------- which driver in the package ----------

    private const string Net = "{4d36e972-e325-11ce-bfc1-08002be10318}", SystemKind = "{4d36e97d-e325-11ce-bfc1-08002be10318}";
    private static string Inf(string guid, string version, string ids, string decoration = "NTamd64.10.0", string more = "") =>
        "[Version]\r\nSignature=\"$WINDOWS NT$\"\r\nClassGuid=" + guid + "\r\nCatalogFile=x.cat\r\nDriverVer=03/05/2024," + version + "\r\n[Manufacturer]\r\n%M%=Dev," + decoration + "\r\n[Dev." + decoration + "]\r\n"
        + string.Concat(ids.Split(' ').Select(i => "%D%=Install, " + i + "\r\n")) + more;

    [Fact]
    public void Only_the_signed_driver_that_names_the_part_for_this_windows_is_taken()
    {
        var lan = Pci("LAN", "VEN_10EC&DEV_8168", "08101028", "15");
        const string id = @"PCI\VEN_10EC&DEV_8168&REV_15";
        (string Path, string Text)[] infs =
        [
            (@"w10\lan.inf", Inf(Net, "2.0.0.0", id)), (@"w10\old\lan.inf", Inf(Net, "1.10.0.0", id)), (@"w11\lan.inf", Inf(Net, "3.0.0.0", id, "NTamd64.10.0...22000")), (@"x86\lan.inf", Inf(Net, "9.0.0.0", id, "NTx86.10.0")),
            (@"unsigned\lan2.inf", Inf(Net, "9.0.0.0", id)), (@"other\wifi.inf", Inf(Net, "9.0.0.0", @"PCI\VEN_10EC&DEV_C821")), (@"kind\any.inf", Inf(Net, "9.0.0.0", @"PCI\CC_0200")),
            (@"fw\fw.inf", Inf("{f2e7dd72-6468-4e36-b6f1-6488f42c1b52}", "9.0.0.0", id)),
        ];
        bool Signed(string path, string text) => !path.StartsWith("unsigned", StringComparison.Ordinal);
        var c = MakerInfs.Choose(infs, [lan], 19044, Signed);
        Assert.Equal([@"w10\lan.inf"], c.Drivers);
        Assert.Empty(c.Extras);
        Assert.Equal([@"w11\lan.inf"], MakerInfs.Choose(infs, [lan], 26100, Signed).Drivers);
        // the version that is there and does not work is no answer; the one before it may be
        Assert.Equal([@"w10\old\lan.inf"], MakerInfs.Choose(infs, [lan with { Version = "2.0.0.0", Code = 10 }], 19044, Signed).Drivers);
        // a part that is known to be of another kind
        Assert.Empty(MakerInfs.Choose(infs, [lan with { ClassGuid = SystemKind }], 19044, Signed).Drivers);
        // nothing signed, but the package is for the part
        var none = MakerInfs.Choose(infs, [lan], 19044, (_, _) => false);
        Assert.Equal((0, true), (none.Drivers.Count, none.Named));
        Assert.False(MakerInfs.Choose(infs, [Pci("ME", "VEN_8086&DEV_A2BA", "08101028", "00")], 19044, Signed).Named);
    }

    [Fact]
    public void What_belongs_to_the_driver_comes_with_it()
    {
        var sound = Pci("Sound", "VEN_8086&DEV_A2F0", "08101028", "00");
        const string id = @"PCI\VEN_8086&DEV_A2F0&SUBSYS_08101028", ext = "{e2f84ce7-8efa-411c-aa69-97454ca4cb57}", swc = "{5c4c3332-344d-483c-8739-259e934c9cc8}";
        (string, string)[] infs =
        [
            ("base.inf", Inf(SystemKind, "2.0.0.0", id)), ("ext.inf", Inf(ext, "1.0.0.0", id, more: "[c]\r\nComponentIDs = VEN_TEST&AID_1 ; the panel\r\n")), ("app.inf", Inf(swc, "1.0.0.0", @"SWC\VEN_TEST&AID_1")),
            ("app2.inf", Inf(swc, "1.0.0.0", @"SWC\VEN_TEST&AID_2")), ("ext2.inf", Inf(ext, "1.0.0.0", @"PCI\VEN_8086&DEV_A2F0&SUBSYS_08111028")),
        ];
        var c = MakerInfs.Choose(infs, [sound], 19044, (_, _) => true);
        Assert.Equal(["base.inf"], c.Drivers);
        Assert.Equal(["ext.inf", "app.inf"], c.Extras);
        Assert.Empty(MakerInfs.Choose(infs[1..], [sound], 19044, (_, _) => true).Extras);      // an add-on without its driver is nothing
    }
}
