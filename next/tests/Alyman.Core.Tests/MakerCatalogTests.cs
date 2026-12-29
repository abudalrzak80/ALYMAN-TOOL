using System.Text;
using Alyman.Core.Drivers;
using Alyman.Core.Makers;
using Alyman.Core.Pc;

namespace Alyman.Core.Tests;

/// <summary>What Dell, HP, Lenovo and ASUS publish for a model: which PC this is, what its list says, and which package and which driver in it is for a part.</summary>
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
    [InlineData("ASUSTeK COMPUTER INC.", "VivoBook_ASUSLaptop X515EA_X515EA", "", "X515EA", PcMaker.Asus, "X515EA")]
    [InlineData("ASUSTeK COMPUTER INC.", "VivoBook_ASUSLaptop X515EA_A515EA", "", "Default string", PcMaker.Asus, "A515EA")]
    [InlineData("ASUSTeK COMPUTER INC.", "X555LAB", "ASUS-NotebookSKU", "X555LAB", PcMaker.Asus, "X555LAB")]
    [InlineData("ASUSTeK COMPUTER INC.", "System Product Name", "SKU", "System Product Name", PcMaker.None, "")]
    [InlineData(null, null, null, null, PcMaker.None, "")]
    public void The_model_is_read_from_what_the_bios_says(string? maker, string? product, string? sku, string? board, PcMaker expected, string code)
    {
        var m = PcModels.Read(maker, product, sku, board);
        Assert.Equal((expected, code), (m.Maker, m.Code));
    }

    [Theory]
    [InlineData("System manufacturer", "System Product Name", "PRIME B450M-A", "ASUSTeK COMPUTER INC.", "PRIME-B450M-A", "PRIME B450M-A")]
    [InlineData("ASUS", "All Series", "H81M-C/CSM", "ASUSTeK COMPUTER INC.", "H81M-CCSM", "H81M-C/CSM")]
    [InlineData("To Be Filled By O.E.M.", "To Be Filled By O.E.M.", "PRIME H310M-K R2.0", "ASUSTeK COMPUTER INC.", "PRIME-H310M-K-R20", "PRIME H310M-K R2.0")]
    [InlineData("", "", "PRIME B550M-A (WI-FI)", "ASUSTeK COMPUTER INC.", "PRIME-B550M-A-(WI-FI)", "PRIME B550M-A (WI-FI)")]
    [InlineData("Default string", "Default string", "P8H61-M LX3 R2.0", "ASUSTeK Computer INC.", "P8H61-M-LX3-R20", "P8H61-M LX3 R2.0")]
    [InlineData("System manufacturer", "System Product Name", "B450M DS3H", "Gigabyte Technology Co., Ltd.", "", "")]
    [InlineData("HP Pavilion 061", "ER890AA-ABA a1410n", "NAGAMI2L", "ASUSTek Computer INC.", "", "")]      // a board ASUS made for HP is HP's
    [InlineData("Medion", "MS-7728", "P8H61-M", "ASUSTeK COMPUTER INC.", "", "")]
    public void A_pc_built_from_parts_is_known_by_its_board(string maker, string product, string board, string boardMaker, string code, string name)
    {
        var m = PcModels.Read(maker, product, "SKU", board, boardMaker);
        Assert.Equal((code.Length > 0 ? PcMaker.Asus : PcMaker.None, code, name), (m.Maker, m.Code, m.Name));
        if (code.Length > 0) Assert.Equal([code], AsusCatalog.NamesOf(m));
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

    // ---------- ASUS ----------

    private static string Asus(string file, string title, string version = "1.2.3.4", string size = "11.25 MB", string date = "2024/08/02", string sum = "", string ids = "", string host = "https://dlcdnets.asus.com/pub/ASUS/") => $$"""
        {"Id":"1","Version":"{{version}}","Title":"{{title}}","Description":"<p>x</p>","FileSize":"{{size}}","ReleaseDate":"{{date}}","IsRelease":"1","DownloadUrl":{"Global":"{{(host + file).Replace("/", "\\/", StringComparison.Ordinal)}}?model=X1","China":null},
        "sha256":{{(sum.Length > 0 ? "\"" + sum + "\"" : "null")}}{{(ids.Length > 0 ? ",\"HardwareInfoList\":[" + string.Join(',', ids.Split('|').Select(i => "{\"hardwareid\":\"" + i.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"}")) + "]" : "")}}}
        """;
    private static string AsusGroup(string name, params string[] files) => "{\"Name\":\"" + name + "\",\"IsDescShow\":true,\"Files\":[" + string.Join(',', files) + "]}";
    private static IReadOnlyList<MakerPackage>? AsusList(int windows, params string[] groups)
    {
        using var s = new MemoryStream(Encoding.UTF8.GetBytes("{\"Result\":{\"Count\":1,\"Obj\":[" + string.Join(',', groups) + "]},\"Status\":\"SUCCESS\",\"Message\":\"\"}"));
        return AsusCatalog.Packages(s, windows);
    }

    [Fact]
    public void Asus_is_asked_for_the_models_names_in_turn_and_this_windows_first()
    {
        var laptop = PcModels.Read("ASUSTeK COMPUTER INC.", "VivoBook_ASUSLaptop X515EA_A515EA", "", "X515EA");
        Assert.Equal(["X515EA", "A515EA"], AsusCatalog.NamesOf(laptop));
        Assert.Equal(["X515EA"], AsusCatalog.NamesOf(PcModels.Read("ASUSTeK COMPUTER INC.", "X515EA", "", "X515EA")));
        var at = AsusCatalog.ListsOf("PRIME-B550M-A-(WI-FI)", 26100);
        Assert.Equal("https://rog.asus.com/support/webapi/product/GetPDDrivers?website=global&model=PRIME-B550M-A-%28WI-FI%29&cpu=PRIME-B550M-A-%28WI-FI%29&osid=52", at[0].AbsoluteUri);
        Assert.Equal([11, 10], at.Select(AsusCatalog.WindowsOf));
        Assert.Equal([10, 11], AsusCatalog.ListsOf("X515EA", 19044).Select(AsusCatalog.WindowsOf));
        Assert.All(at, u => Assert.True(MakerPackages.IsTrusted(PcMaker.Asus, u)));
        Assert.DoesNotContain("&x=1", AsusCatalog.ListsOf("A1&x=1", 26100)[0].Query, StringComparison.Ordinal);
        Assert.False(MakerPackages.IsTrusted(PcMaker.Asus, new Uri("https://dlcdnets.asus.com.example.net/a.exe")));
        Assert.False(MakerPackages.IsTrusted(PcMaker.Asus, new Uri("http://dlcdnets.asus.com/a.exe")));
    }

    [Fact]
    public void An_asus_list_is_read_with_what_it_says_and_what_it_leaves_out()
    {
        var all = AsusList(11,
            AsusGroup("Wireless", Asus("nb/WLAN_1.exe", "Intel WLAN Driver", "V23.40.0.4", sum: S('A'), ids: @"PCI\VEN_8086&DEV_A0F0&SUBSYS_00748086|PCI\VEN_8086&DEV_A0F0&SUBSYS_00748086;PCI\VEN_8086&DEV_51F0|PCI\CC_0280")),
            AsusGroup("Chipset", Asus("nb/IO.exe", "Intel I2C Driver", sum: S('B'), ids: @"*ATK4001|ACPI\INT3446;ACPI\INT3447, ACPI\PNP0C50", size: "164.11 KB"),
                Asus("mb/chip set 1.zip", "Chipset driver V1.2.3.4 for Windows 11 64-bit", size: "1.5 GB")),
            AsusGroup("LAN", Asus("mb/DRV_LAN_RTK_8111.zip", "Realtek LAN driver")), AsusGroup("VGA Drivers", Asus("mb/VGA.zip", "AMD VGA driver")),
            AsusGroup("BIOS-Utilities", Asus("mb/flash.exe", "BIOS tool", sum: S('C'), ids: @"PCI\VEN_8086&DEV_1111")),
            AsusGroup("Software and Utility", Asus("nb/app.exe", "MyASUS", sum: S('D')), Asus("nb/sci.exe", "ASUS System Control Interface v3", sum: S('E'), ids: @"ACPI\ASUS2018")),
            AsusGroup("Audio", Asus("nb/a.rar", "Realtek Audio"), Asus("nb/b.exe", "Realtek Audio", sum: "12ab", ids: @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256"), Asus("nb/c.exe", "Realtek Audio", size: "0 KB"), Asus("x", "In the shop", host: "https://www.microsoft.com/store/"),
                Asus("nb/d.exe", "Realtek Audio", host: "https://example.com/")))!;
        Assert.Equal(["WLAN_1", "IO", "chip set 1", "DRV_LAN_RTK_8111", "VGA", "sci"], all.Select(p => p.Id));
        var wifi = all[0];
        Assert.Equal((PcMaker.Asus, "Net", "23.40.0.4", new DateTime(2024, 8, 2), 11, S('a'), (long)(11.25 * (1 << 20)), "https://dlcdnets.asus.com/pub/ASUS/nb/WLAN_1.exe", ""),
            (wifi.Maker, wifi.Class, wifi.Version, wifi.Date, wifi.ForWindows, wifi.Sum, wifi.Bytes, wifi.Url.AbsoluteUri, wifi.About));
        Assert.Equal([@"PCI\VEN_8086&DEV_A0F0&SUBSYS_00748086", @"PCI\VEN_8086&DEV_51F0"], wifi.Ids);
        Assert.Equal([@"ACPI\ATK4001", @"ACPI\INT3446", @"ACPI\INT3447"], all[1].Ids);
        Assert.Equal(("Chipset driver", "System", 3L << 29, ""), (all[2].Title, all[2].Class, all[2].Bytes, all[2].Sum));
        Assert.Equal(["Net", "Display"], [all[3].Class, all[4].Class]);
        Assert.Equal("LAN Realtek LAN driver DRV LAN RTK 8111", all[3].About);

        Assert.Empty(AsusList(11)!);
        using var none = new MemoryStream("""{"Result":null,"Status":"FAIL","Message":"FAIL"}"""u8.ToArray());
        Assert.Null(AsusCatalog.Packages(none, 11));
        foreach (string s in new[] { "<html>busy</html>", "", "[]", "{}", "7" })
        {
            using var other = new MemoryStream(Encoding.UTF8.GetBytes(s));
            Assert.Throws<InvalidDataException>(() => AsusCatalog.Packages(other, 11));
        }
        // other shapes than expected are passed over, not a crash
        Assert.Empty(AsusList(11, "7", "{}", "{\"Name\":3,\"Files\":{}}", "{\"Name\":\"LAN\",\"Files\":[1,{},{\"DownloadUrl\":null},{\"DownloadUrl\":{\"Global\":\"no address\"},\"HardwareInfoList\":[null,{\"hardwareid\":5}]}]}")!);
    }

    [Fact]
    public void A_package_in_both_lists_is_one_with_all_its_devices()
    {
        string plain = Asus("a.exe", "Realtek Ethernet", sum: S('a'));
        var one = Assert.Single(MakerPackages.Joined([.. AsusList(10, AsusGroup("LAN", plain))!, .. AsusList(11, AsusGroup("LAN", Asus("a.exe", "Realtek Ethernet", sum: S('a'), ids: @"PCI\VEN_10EC&DEV_8168")))!]));
        Assert.Equal((10, 1, ""), (one.ForWindows, one.Ids.Count, one.About));
        Assert.NotEmpty(Assert.Single(MakerPackages.Joined([.. AsusList(10, AsusGroup("LAN", plain))!, .. AsusList(11, AsusGroup("LAN", plain))!])).About);
    }

    [Fact]
    public void Without_devices_a_package_is_tried_only_for_a_part_without_a_driver_of_its_kind_and_chip_maker()
    {
        var all = AsusList(11,
            AsusGroup("LAN", Asus("DRV_LAN_Realtek_8125_1.zip", "Realtek LAN driver", "1125.27.50", date: "2025/12/31"), Asus("DRV_LAN_RTK_8111_1.zip", "Realtek LAN driver", "1168.22.1", date: "2025/03/10"),
                Asus("DRV_LAN_RTK_8111_0.zip", "Realtek LAN driver", "1168.19.7", date: "2024/09/23"), Asus("DRV_LAN_Intel.zip", "Intel LAN driver", date: "2026/01/01")),
            AsusGroup("Wireless", Asus("DRV_WiFi_RTK.zip", "Realtek Wi-Fi driver", date: "2026/01/01"), Asus("DRV_WiFi_MediaTek.zip", "MediaTek WiFi driver")),
            AsusGroup("Bluetooth", Asus("DRV_BT_RTK.zip", "Realtek Bluetooth driver"), Asus("DRV_BT_MTK.zip", "MediaTek Bluetooth driver")),
            AsusGroup("Audio", Asus("DRV_Audio.zip", "Realtek Audio Driver"), Asus("ICE.zip", "ICEsound")), AsusGroup("Chipset", Asus("Chipset.zip", "Intel Chipset driver")))!;
        string[] For(PcPart p) => MakerPackages.For(p, all, 26100).Select(x => x.Id).ToArray();
        var lan = Pci("LAN", "VEN_10EC&DEV_8168", "86771043", "15", "0200");
        Assert.Equal(["DRV_LAN_RTK_8111_1", "DRV_LAN_RTK_8111_0", "DRV_LAN_Realtek_8125_1"], For(lan));
        Assert.Equal("DRV_LAN_Realtek_8125_1", For(Pci("LAN", "VEN_10EC&DEV_8125", "87D71043", "05", "0200"))[0]);
        Assert.Equal(["DRV_WiFi_RTK"], For(Pci("Wi-Fi", "VEN_10EC&DEV_C821", "00000000", "00", "0280")));
        Assert.Equal(["DRV_WiFi_MediaTek"], For(Pci("Wi-Fi", "VEN_14C3&DEV_7961", "00000000", "00", "0280")));
        Assert.Equal(["DRV_LAN_Intel"], For(Pci("LAN", "VEN_8086&DEV_15F3", "00000000", "00", "0200")));
        Assert.Equal(["DRV_Audio"], For(Part("Sound", 28, @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0887&SUBSYS_10438445")));
        // the card's builder has his number on it, not the chip's maker: both are tried
        Assert.Equal(["DRV_BT_RTK", "DRV_BT_MTK"], For(Part("Bluetooth", 28, @"USB\VID_13D3&PID_3563&REV_0100", @"USB\Class_E0&SubClass_01&Prot_01")));
        Assert.Equal(["DRV_BT_RTK"], For(Part("Bluetooth", 28, @"USB\VID_0BDA&PID_C821", @"USB\Class_E0&SubClass_01&Prot_01")));
        // a phone that shares its internet is of the same USB class
        Assert.Empty(For(Part("Phone", 28, @"USB\VID_04E8&PID_6863&MI_00", @"USB\Class_E0&SubClass_01&Prot_03", @"USB\Class_E0&SubClass_01", @"USB\Class_E0")));
        // nothing for a part that works, nor for a kind that says nothing
        Assert.Empty(For(lan with { Code = 0, Class = "Net" }));
        Assert.Empty(For(Pci("ME", "VEN_8086&DEV_A2BA", "86941043", "00", "0780")));

        // one that says which devices comes first, whatever its age
        var named = AsusList(10, AsusGroup("LAN", Asus("named.exe", "Realtek LAN", date: "2015/01/01", ids: @"PCI\VEN_10EC&DEV_8168")))!;
        Assert.Equal("named", MakerPackages.For(lan, all.Concat(named), 26100)[0].Id);
        var offer = Assert.Single(MakerPackages.Offers([lan], all, 26100));
        Assert.Equal((true, UpdateAdvice.Recommended, "ASUS"), (offer.Guess, offer.Advice, offer.Manufacturer));
        Assert.Contains("وبتنفحص", offer.Why, StringComparison.Ordinal);
        Assert.False(MakerPackages.Offers([lan], named, 26100)[0].Guess);

        // the other of two that bear one title is for another chip: still tried
        var tries = new MakerTries(MakerPackages.For(lan, all, 26100));
        tries.NotForPart(tries.Next()!);
        Assert.Equal("DRV_LAN_Realtek_8125_1", tries.Next()!.Id);
        Assert.Null(tries.Next());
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
            (@"fw\fw.inf", Inf("{f2e7dd72-6468-4e36-b6f1-6488f42c1b52}", "9.0.0.0", id)), (@"w10\WinPE\64\setup.inf", Inf(Net, "2.0.0.0", id)),
        ];
        bool Signed(string path, string text) => !path.StartsWith("unsigned", StringComparison.Ordinal);
        var c = MakerInfs.Choose(infs, [lan], 19044, Signed);
        Assert.Equal([@"w10\lan.inf"], c.Drivers);
        Assert.Empty(c.Extras);
        Assert.Equal([@"w11\lan.inf"], MakerInfs.Choose(infs, [lan], 26100, Signed).Drivers);
        // drivers of other names, for Windows before this one: the one Windows would take itself, without the others
        (string, string)[] each =
        [
            (@"7\win7.inf", Inf(Net, "7.0.0.0", id, "NTamd64").Replace("03/05/2024", "01/15/2015", StringComparison.Ordinal)), (@"10\win10.inf", Inf(Net, "10.0.0.0", id, "NTamd64").Replace("03/05/2024", "05/05/2015", StringComparison.Ordinal)),
            (@"8\win8.inf", Inf(Net, "8.0.0.0", id, "NTamd64").Replace("03/05/2024", "01/15/2015", StringComparison.Ordinal)),
        ];
        Assert.Equal([@"10\win10.inf"], MakerInfs.Choose(each, [lan], 19044, Signed).Drivers);
        Assert.Equal([@"7\win7.inf"], MakerInfs.Choose([.. each[1..], (@"7\win7.inf", Inf(Net, "7.0.0.0", @"PCI\VEN_10EC&DEV_8168&SUBSYS_08101028", "NTamd64"))], [lan], 19044, Signed).Drivers);      // names this very board
        Assert.Equal(2, MakerInfs.Choose([.. each, (@"wifi.inf", Inf(Net, "9.0.0.0", @"PCI\VEN_10EC&DEV_C821"))], [lan, Pci("Wi-Fi", "VEN_10EC&DEV_C821", "08101028", "00")], 19044, Signed).Drivers.Count);      // one for each part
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
