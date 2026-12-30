using System.Security.Cryptography;
using System.Text;
using Alyman.Core.Pc;
using Alyman.Core.Programs;

namespace Alyman.Core.Tests;

public class ProgramListTests
{
    private static byte[] File(string name) => System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "programs", name));

    [Fact]
    public void A_file_of_several_blocks_is_unpacked_as_it_was()
    {
        var bytes = MsZip.Open(File("versions.mszyml"), 1 << 20);
        Assert.NotNull(bytes);
        Assert.Equal(File("versions.yml"), bytes);
        Assert.True(bytes.Length > 2 * 32768);
    }

    [Fact]
    public void A_damaged_or_too_long_packed_file_is_refused()
    {
        var whole = File("versions.mszyml");
        Assert.Null(MsZip.Open(whole, 1000));
        Assert.Null(MsZip.Open(whole.AsSpan(0, whole.Length - 40), 1 << 20));
        Assert.Null(MsZip.Open([], 1 << 20));
        Assert.Null(MsZip.Open("PK\u0003\u0004 not one of these at all, really"u8, 1 << 20));
        for (int i = 0; i < whole.Length; i += 97)
        {
            var bad = (byte[])whole.Clone();
            bad[i] ^= 0x5A;
            _ = MsZip.Open(bad, 1 << 20);           // whatever comes out, it ends
        }
    }

    [Fact]
    public void The_list_is_read_without_a_database_engine()
    {
        var rows = SqliteTable.Rows(File("list.db"), "packages");
        Assert.NotNull(rows);
        Assert.Equal(200, rows.Count);
        Assert.Equal(Enumerable.Range(1, 200).Select(i => (object?)(long)i), rows.Select(r => r[0]));
        Assert.Equal("برنامج 0", rows[0][2]);
        Assert.Equal("Program 1", rows[1][2]);
        Assert.Null(rows[1][3]);
        Assert.Equal("m", rows[0][3]);
        // a row that does not fit on its page
        Assert.Equal(string.Concat(Enumerable.Repeat("Program ", 300)) + "150", rows[150][2]);
        Assert.Null(SqliteTable.Rows(File("list.db"), "nothing"));
    }

    [Fact]
    public void A_damaged_list_ends_and_never_hangs()
    {
        var whole = File("list.db");
        Assert.Null(SqliteTable.Rows([], "packages"));
        Assert.Null(SqliteTable.Rows(whole[..3000], "packages"));
        for (int i = 100; i < whole.Length; i += 211)
        {
            var bad = (byte[])whole.Clone();
            bad[i] ^= 0xFF;
            _ = SqliteTable.Rows(bad, "packages");
        }
    }

    [Fact]
    public void From_the_list_to_the_newest_version_every_step_has_its_fingerprint()
    {
        var found = ProgramList.Read(File("list.db"), ["shop.demo", "Not.There"]);
        Assert.NotNull(found);
        var p = Assert.Single(found).Value;
        Assert.Equal("900.0", p.Latest);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File("versions.mszyml"))), p.Hash);
        Assert.Equal("https://cdn.winget.microsoft.com/cache/packages/Shop.Demo/" + p.Hash[..8] + "/versionData.mszyml", ProgramList.VersionsUrl(p).AbsoluteUri);
        var v = ProgramList.Newest(File("versions.mszyml"), p.Latest);
        Assert.NotNull(v);
        Assert.Equal("900.0", v.Version);
        Assert.Equal("https://cdn.winget.microsoft.com/cache/manifests/s/Shop/Demo/900.0/0000", ProgramList.DescriptionUrl(v).AbsoluteUri);
        Assert.Equal("899.0", ProgramList.Newest(File("versions.mszyml"), "899.0")!.Version);
        Assert.Equal("900.0", ProgramList.Newest(File("versions.mszyml"), "no such version")!.Version);
    }

    private static readonly string Sum = new('a', 64), Other = new('B', 64);

    private static readonly string Description = $"""
        # made by a program
        PackageIdentifier: Shop.Demo
        PackageVersion: 7.0
        InstallerType: nullsoft
        Scope: machine
        InstallerSwitches:
          Silent: '/S /x="it''s"'
          Custom: "a\tb \"c\" \u0645"
        Installers:
        - Architecture: arm64
          InstallerUrl: https://dl.demo-maker.com/demo-arm.exe
          InstallerSha256: {Sum}
        - Architecture: x64
          Scope: user
          InstallerUrl: https://dl.demo-maker.com/demo-user.exe
          InstallerSha256: {Sum}
        - Architecture: x64
          InstallerUrl: https://dl.demo-maker.com/demo.exe
          InstallerSha256: {Other}
          AppsAndFeaturesEntries:
          - DisplayName: Demo
            ProductCode: '1'
        - Architecture: x64
          InstallerLocale: de-DE
          InstallerUrl: https://dl.demo-maker.com/demo-de.exe
          InstallerSha256: {Sum}
        - Architecture: x64
          InstallerType: zip
          NestedInstallerType: inno
          NestedInstallerFiles:
          - RelativeFilePath: Software\setup.exe
          InstallerUrl: https://demo-maker.com/demo.zip
          InstallerSha256: {Sum}
        - Architecture: x64
          InstallerUrl: http://dl.demo-maker.com/not-safe.exe
          InstallerSha256: {Sum}
        ReleaseNotes: |-
          - one: thing
            another

          last
        ShortDescription: a text that goes on
          over two lines

          and a paragraph
        Tags:
        - a
        - "b: c"
        ManifestType: merged
        """;

    private static ProgramPart Part(string kind = "nullsoft", string from = "demo-maker.com/", string arch = "x64") => new("Shop.Demo", arch, kind, "/S", from, null, "^Demo");

    [Fact]
    public void The_description_is_read_as_written()
    {
        var y = YamlLite.Read(Description);
        Assert.NotNull(y);
        Assert.Equal("/S /x=\"it's\"", y["InstallerSwitches"]["Silent"].Text);
        Assert.Equal("a\tb \"c\" م", y["InstallerSwitches"]["Custom"].Text);
        Assert.Equal("a text that goes on over two lines\nand a paragraph", y["ShortDescription"].Text);
        Assert.Equal(["a", "b: c"], y["Tags"].Items.Select(i => i.Text));
        Assert.Equal("merged", y["ManifestType"].Text);
        Assert.Equal(6, y["Installers"].Items.Count);
        Assert.Null(y["nothing"]["at all"].Text);
    }

    [Theory]
    [InlineData("a: 1\na: 2")]
    [InlineData("a: \"open")]
    [InlineData("a: {b: 1}")]
    [InlineData("a: &x 1\nb: *x")]
    [InlineData("a: 1\n   b: 2\n c: 3")]
    [InlineData("just a text")]
    public void What_is_not_understood_is_refused_as_a_whole(string text) => Assert.Null(YamlLite.Read(text));

    [Fact]
    public void Only_the_installer_ALYMAN_knows_is_chosen()
    {
        var all = ProgramList.Installers(Description, "shop.demo");
        Assert.NotNull(all);
        Assert.Equal(5, all.Count);                                     // the one without https is not even listed
        var i = ProgramList.Choose(all, Part());
        Assert.Equal("https://dl.demo-maker.com/demo.exe", i!.Url.AbsoluteUri);
        Assert.Equal(new string('b', 64), i.Sha256);
        var zip = ProgramList.Choose(all, Part("zip/inno"));
        Assert.Equal(@"Software\setup.exe", zip!.Inside);
        Assert.Null(ProgramList.Choose(all, Part("burn")));             // the maker changed how it installs
        Assert.Null(ProgramList.Choose(all, Part(from: "another.com/")));
        Assert.Null(ProgramList.Choose(all, Part(arch: "x86")));
        Assert.Null(ProgramList.Installers(Description, "Shop.Other"));
        Assert.Null(ProgramList.Installers("not one", "Shop.Demo"));
    }

    [Theory]
    [InlineData("https://downloadcenter.samsung.com/content/x.exe", "samsung.com/", true)]
    [InlineData("https://samsung.com/x.exe", "samsung.com/", true)]
    [InlineData("https://notsamsung.com/x.exe", "samsung.com/", false)]
    [InlineData("https://samsung.com.evil.net/x.exe", "samsung.com/", false)]
    [InlineData("http://samsung.com/x.exe", "samsung.com/", false)]
    [InlineData("https://samsung.com:8443/x.exe", "samsung.com/", false)]
    [InlineData("https://samsung.com@evil.net/x.exe", "samsung.com/", false)]
    [InlineData("https://github.com/ip7z/7zip/releases/download/1/a.exe", "github.com/ip7z/7zip/releases/download/", true)]
    [InlineData("https://github.com/someone/7zip/releases/download/1/a.exe", "github.com/ip7z/7zip/releases/download/", false)]
    [InlineData("https://github.com/ip7z/7zip/releases/download/../../../../x/y/a.exe", "github.com/ip7z/7zip/releases/download/", false)]
    public void Only_the_makers_address_will_do(string url, string from, bool yes) => Assert.Equal(yes, ProgramList.Official(new Uri(url), from));

    [Theory]
    [InlineData("CN=\"Samsung Electronics Co., Ltd.\", OU=Mobile, O=\"Samsung Electronics Co., Ltd.\", L=Suwon, C=KR", "Samsung Electronics Co., Ltd.", true)]
    [InlineData("CN=.NET, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", "Microsoft Corporation", true)]
    [InlineData("CN=Microsoft Corporation, O=Somebody, C=US", "Microsoft Corporation", false)]
    [InlineData("CN=x, O=Microsoft Corporation Partners, C=US", "Microsoft Corporation", false)]
    [InlineData("CN=\"x, O=Microsoft Corporation\", O=Somebody, C=US", "Microsoft Corporation", false)]
    [InlineData("CN=Kowalczyk, C=PL", "Microsoft Corporation", false)]
    [InlineData(null, "Microsoft Corporation", false)]
    public void Only_that_company_is_the_signer(string? subject, string company, bool yes) => Assert.Equal(yes, ProgramList.IsSigner(subject, company));
}

public class ShopProgramsTests
{
    private static InstalledApp App(string name, string version = "1.0", string publisher = "", string site = "") => new(name, version, publisher, site);

    [Theory]
    [InlineData("Microsoft Windows Desktop Runtime - 10.0.16 (x64)", "80.64.63230", "10.0.16")]
    [InlineData("AnyDesk", "ad 9.8.6", "9.8.6")]
    [InlineData("7-Zip 26.06 (x64)", "26.06", "26.06")]
    [InlineData("Microsoft Visual C++ 2010  x64 Redistributable - 10.0.40219", "10.0.40219", "10.0.40219")]
    [InlineData("iTunes", "", "")]
    public void A_version_is_shown_as_people_know_it(string name, string version, string shown) => Assert.Equal(shown, ShopPrograms.Shown(App(name, version)));

    [Fact]
    public void After_a_format_the_first_page_names_what_is_missing()
    {
        InstalledApp[] had = [App("WinRAR 7.30 (64-bit)", publisher: "win.rar GmbH"), App("Chimera Tool", publisher: "Chimera"), App("Photo Editor")];
        Assert.Equal(string.Empty, ShopPrograms.Notice(ShopPrograms.Rows([], true, []), ShopPrograms.Others([])));       // a new shop is not nagged
        Assert.Contains("WinRAR", ShopPrograms.Notice(ShopPrograms.Rows([], true, had), ShopPrograms.Others(had)), StringComparison.Ordinal);
        Assert.Contains("Chimera", ShopPrograms.Notice(ShopPrograms.Rows(had, true, had), ShopPrograms.Others(had[1..])), StringComparison.Ordinal);
        Assert.Equal(string.Empty, ShopPrograms.Notice(ShopPrograms.Rows([], true, had[2..]), ShopPrograms.Others(had[2..])));      // ordinary programs only wait in the list
        var many = ShopPrograms.Rows([], true, [App("WinRAR"), App("7-Zip 26.06 (x64)"), App("Google Chrome"), App("VLC media player"), App("AnyDesk"), App("iTunes")]);
        Assert.True(many.Count(r => r.Had) > 4);
        Assert.EndsWith("وغيرهن", ShopPrograms.Notice(many, []), StringComparison.Ordinal);
    }

    [Fact]
    public void The_catalogue_holds_together()
    {
        Assert.Equal(ShopPrograms.All.Count, ShopPrograms.All.Select(p => p.Id).Distinct().Count());
        foreach (var p in ShopPrograms.All)
        {
            Assert.Matches("^[a-z0-9]+$", p.Id);
            Assert.StartsWith("https://", p.Page, StringComparison.Ordinal);
            Assert.NotEmpty(p.Parts);
            if (p.Needs is { } need) Assert.NotNull(ShopPrograms.Find(need));
            foreach (var x in p.Parts)
            {
                Assert.Contains('/', x.From);
                Assert.True(x.Signer is not null || !x.Evergreen, p.Id + ": without a signature only the fingerprint can decide");
                Assert.True(x.Kind == ShopPrograms.Feature || ProgramList.IsId(x.Package), x.Package);
            }
        }
    }

    /// <summary>The names the makers' installers write in Windows' list, as Microsoft's list and real PCs have them.</summary>
    [Theory]
    [InlineData("vc2005", 0, "Microsoft Visual C++ 2005 Redistributable")]
    [InlineData("vc2005", 1, "Microsoft Visual C++ 2005 Redistributable (x64)")]
    [InlineData("vc2008", 0, "Microsoft Visual C++ 2008 Redistributable - x86 9.0.30729.6161")]
    [InlineData("vc2008", 1, "Microsoft Visual C++ 2008 Redistributable - x64 9.0.30729.6161")]
    [InlineData("vc2010", 0, "Microsoft Visual C++ 2010  x86 Redistributable - 10.0.40219")]
    [InlineData("vc2010", 1, "Microsoft Visual C++ 2010  x64 Redistributable - 10.0.40219")]
    [InlineData("vc2012", 0, "Microsoft Visual C++ 2012 Redistributable (x86) - 11.0.61030")]
    [InlineData("vc2013", 1, "Microsoft Visual C++ 2013 Redistributable (x64) - 12.0.40664")]
    [InlineData("vc2015", 0, "Microsoft Visual C++ 2015-2022 Redistributable (x86) - 14.44.35211")]
    [InlineData("vc2015", 1, "Microsoft Visual C++ v14 Redistributable (x64) - 14.52.37029")]
    [InlineData("vc2015", 1, "Microsoft Visual C++ 2022 X64 Minimum Runtime - 14.44.35211")]
    [InlineData("net8", 0, "Microsoft Windows Desktop Runtime - 8.0.34 (x64)")]
    [InlineData("net10", 0, "Microsoft Windows Desktop Runtime 10.0.16 (x64)")]
    [InlineData("smartswitch", 0, "Smart Switch")]
    [InlineData("hisuite", 0, "HiSuite")]
    [InlineData("honorsuite", 0, "HonorSuite")]
    [InlineData("itunes", 0, "iTunes")]
    [InlineData("7zip", 0, "7-Zip 26.06 (x64)")]
    [InlineData("winrar", 0, "WinRAR 7.30 (64-bit)")]
    [InlineData("notepadpp", 0, "Notepad++ (64-bit x64)")]
    [InlineData("everything", 0, "Everything 1.4.1.1032 (x64)")]
    [InlineData("chrome", 0, "Google Chrome")]
    [InlineData("firefox", 0, "Mozilla Firefox (x64 en-US)")]
    [InlineData("telegram", 0, "Telegram Desktop")]
    [InlineData("vlc", 0, "VLC media player")]
    [InlineData("sumatra", 0, "SumatraPDF")]
    [InlineData("anydesk", 0, "AnyDesk")]
    [InlineData("teamviewer", 0, "TeamViewer")]
    [InlineData("ultraviewer", 0, "UltraViewer version 6.6.124")]
    public void Each_program_is_known_by_the_name_Windows_lists(string id, int part, string name)
    {
        var app = App(name, "99.0");
        foreach (var p in ShopPrograms.All)
            for (int i = 0; i < p.Parts.Count; i++)
                Assert.Equal(p.Id == id && i == part, ShopPrograms.State(p.Parts[i], [app]) != ProgramState.Missing);
    }

    [Fact]
    public void Half_of_a_pair_is_missing_and_an_old_runtime_is_old()
    {
        var vc = ShopPrograms.Find("vc2015")!;
        var x86 = App("Microsoft Visual C++ v14 Redistributable (x86) - 14.52.37029", "14.52.37029.0");
        Assert.Equal(ProgramState.Missing, ShopPrograms.State(vc, [x86], false));
        Assert.Equal(ProgramState.Old, ShopPrograms.State(vc, [x86, App("Microsoft Visual C++ 2015 Redistributable (x64) - 14.0.24215", "14.0.24215.1")], false));
        Assert.Equal(ProgramState.Here, ShopPrograms.State(vc, [x86, App("Microsoft Visual C++ 2015 Redistributable (x64) - 14.0.24215", "14.0.24215.1"),
            App("Microsoft Visual C++ v14 Redistributable (x64) - 14.52.37029", "14.52.37029.0")], false));
    }

    [Theory]
    [InlineData("14.52.37029.0", "14.40", 1)]
    [InlineData("14.0.24215.1", "14.40", -1)]
    [InlineData("7", "7.0", 0)]
    [InlineData("v?", "0.0", 0)]
    [InlineData("99999999999.1", "0.0", 0)]
    public void Versions_are_compared_as_numbers(string a, string b, int sign) => Assert.Equal(sign, Math.Sign(ShopPrograms.Number(a).CompareTo(ShopPrograms.Number(b))));

    [Fact]
    public void After_a_format_what_was_there_is_chosen_and_the_rest_is_left_to_the_technician()
    {
        var before = new[] { App("7-Zip 25.01 (x64)"), App("AnyDesk"), App("Chimera Tool", "40.1") };
        var rows = ShopPrograms.Rows([App("Google Chrome", "159.0")], netFx3: true, before);
        ProgramRow Of(string id) => rows.Single(r => r.Program.Id == id);
        Assert.True(Of("7zip") is { Had: true, Chosen: true, State: ProgramState.Missing });
        Assert.True(Of("anydesk") is { Had: true, Chosen: true });
        Assert.True(Of("teamviewer") is { Had: false, Chosen: false, State: ProgramState.Missing });      // remote control is never proposed
        Assert.True(Of("vc2010") is { Had: false, Chosen: true });
        Assert.True(Of("chrome") is { State: ProgramState.Here, Version: "159.0", Chosen: false });
        Assert.True(Of(ShopPrograms.NetFx3) is { State: ProgramState.Here, Chosen: false });
        Assert.All(ShopPrograms.Rows([], false, []).Where(r => r.Program.Group == ProgramGroup.Remote), r => Assert.False(r.Chosen));
    }

    [Fact]
    public void What_ALYMAN_cannot_fetch_is_named_with_the_site_it_wrote_itself()
    {
        var others = ShopPrograms.Others([
            App("Photo Editor", "3", "Somebody", "http://photo.example.org/help"), App("Pandora Tool", "8.1", "", "javascript:alert(1)"), App("7-Zip 25.01 (x64)"),
            App("Intel(R) Graphics Driver"), App("Microsoft Visual C++ 2010  x64 Redistributable - 10.0.40219"), App("Samsung USB Driver for Mobile Phones"), App("photo editor")]);
        Assert.Equal(["Pandora Tool", "Photo Editor"], others.Select(o => o.Name));
        Assert.True(others[0].ShopTool);
        Assert.Equal(string.Empty, others[0].Site);
        Assert.Equal("https://photo.example.org/help", others[1].Site);
    }

    [Theory]
    [InlineData("file:///c:/x.exe")]
    [InlineData("https://192.168.1.1/")]
    [InlineData("https://localhost/")]
    [InlineData("https://user:pw@site.com/")]
    [InlineData("")]
    [InlineData(null)]
    public void A_site_that_is_none_is_not_shown(string? written) => Assert.Equal(string.Empty, ShopPrograms.Site(written));

    [Fact]
    public void Asking_for_a_program_brings_what_it_needs_first()
    {
        Assert.Equal(["vc2015", "honorsuite", "winrar"], ShopPrograms.Asked("winrar, honorsuite", _ => ProgramState.Missing)!.Select(p => p.Id));
        Assert.Equal(["honorsuite"], ShopPrograms.Asked("honorsuite", p => p.Id == "vc2015" ? ProgramState.Here : ProgramState.Missing)!.Select(p => p.Id));
        Assert.Null(ShopPrograms.Asked("winrar,something", _ => ProgramState.Missing));
        Assert.Empty(ShopPrograms.Asked("", _ => ProgramState.Missing)!);

        // for a phone's driver: the maker's program, unless it is here already and only its driver is gone
        foreach (var plan in Alyman.Core.Drivers.DriverInstallPlan.Keys.Select(k => Alyman.Core.Drivers.DriverInstallPlan.For(k)!).Where(p => p.Method == Alyman.Core.Drivers.InstallMethod.Winget))
        {
            Assert.Equal(plan.Program.Length > 0, ShopPrograms.Bringing(plan.Program, _ => ProgramState.Missing).Any(p => p.Id == plan.Program));
            Assert.Equal(plan.Program.Length > 0, ShopPrograms.Bringing(plan.Program, _ => ProgramState.Old).Count > 0);
            Assert.Empty(ShopPrograms.Bringing(plan.Program, _ => ProgramState.Here));
            Assert.NotNull(Alyman.Core.Devices.ModeDrivers.Find(plan.Key));      // the driver alone can be fetched for each of them
        }
    }

    [Theory]
    [InlineData(0, SetupEnd.Done)]
    [InlineData(3010, SetupEnd.Restart)]
    [InlineData(1641, SetupEnd.Restart)]
    [InlineData(1638, SetupEnd.Newer)]
    [InlineData(1618, SetupEnd.Busy)]
    [InlineData(1602, SetupEnd.Refused)]
    [InlineData(1603, SetupEnd.Failed)]
    [InlineData(-1, SetupEnd.Failed)]
    public void Exit_codes_are_read(int code, SetupEnd end) => Assert.Equal(end, ShopPrograms.End(code));
}

public class ProgramMemoryTests
{
    private static InstalledApp App(string name, string version = "1.0") => new(name, version, "Maker");

    [Fact]
    public void A_format_turns_what_was_there_into_what_is_missed()
    {
        var old = ProgramMemory.Empty.Learn("old", [App("Chimera Tool"), App("7-Zip 25.01 (x64)", "25.01"), App("Google Chrome")]);
        Assert.Empty(old.Before);
        var fresh = ProgramMemory.Parse(ProgramMemory.Serialize(old)).Learn("new", [App("7-Zip 26.06 (x64)", "26.06")]);
        Assert.Equal(["Chimera Tool", "Google Chrome"], fresh.Before.Select(a => a.Name));
        // one comes back, and stays off the list also when it is removed again
        var later = fresh.Learn("new", [App("7-Zip 26.06 (x64)"), App("Google Chrome")]).Learn("new", [App("7-Zip 26.06 (x64)")]);
        Assert.Equal(["Chimera Tool"], later.Before.Select(a => a.Name));
        Assert.Empty(later.Forget().Before);
        // two formats in a row: nothing gets lost
        Assert.Equal(["7-Zip 26.06 (x64)", "Chimera Tool"], later.Learn("newer", []).Before.Select(a => a.Name));
    }

    [Fact]
    public void A_program_removed_on_the_same_Windows_is_not_missed()
    {
        var m = ProgramMemory.Empty.Learn("w", [App("A"), App("B")]);
        Assert.Empty(m.Learn("w", [App("A")]).Before);
        Assert.Same(m, m.Learn("w", [App("A"), App("B")]));
        Assert.Same(m, m.Learn(string.Empty, []));                       // Windows did not say which one it is
    }

    [Fact]
    public void An_old_kit_brings_its_own_list()
    {
        var m = ProgramMemory.Empty.Learn("new", [App("A")]).Had([App("A"), App("B"), App("C 2.0")], [App("A")]);
        Assert.Equal(["B", "C 2.0"], m.Before.Select(a => a.Name));
        Assert.Same(m, m.Had([App("B")], [App("A")]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"Version":1}""")]
    public void A_file_that_is_not_ours_is_an_empty_one(string? json)
    {
        Assert.Equal(ProgramMemory.Empty, ProgramMemory.Parse(json));
        if (json is not null) Assert.False(ProgramMemory.IsGood(json));
    }

    [Fact]
    public void The_file_of_an_older_kit_without_sites_is_read()
    {
        var m = ProgramMemory.Parse("""{"Version":1,"Windows":"w","Now":[{"Name":"A","Version":"1","Publisher":"P"},null,{"Name":""}],"Before":[]}""");
        Assert.Equal(new InstalledApp("A", "1", "P"), Assert.Single(m.Now));
    }

    [Theory]
    [InlineData("7-Zip 26.06 (x64)", "7-Zip (x64)")]
    [InlineData("Everything 1.4.1.1032 (x64)", "Everything (x64)")]
    [InlineData("WinRAR 7.30 (64-bit)", "WinRAR (64-bit)")]
    [InlineData("3uTools", "3uTools")]
    [InlineData("Odin3 v3.14.4", "Odin3")]
    public void Names_are_compared_without_their_version(string name, string plain) => Assert.Equal(plain, ProgramMemory.Plain(name));
}
