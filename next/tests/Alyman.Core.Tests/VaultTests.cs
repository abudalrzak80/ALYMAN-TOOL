using Alyman.Core.Devices;
using Alyman.Core.Drivers;

namespace Alyman.Core.Tests;

public sealed class UsbIdsTests
{
    private const string Sample = "# comment\n0e8d  MediaTek Inc.\n\t2000  MT65xx Preloader\n\t\t00  interface line (ignored)\n05c6  Qualcomm, Inc.\n\t9008  Gobi Wireless Modem (QDL mode)\nC 03  Human Interface Device\n\t01  Boot Interface Subclass\n";

    [Fact]
    public void Parses_vendors_and_devices_and_ignores_class_and_interface_sections()
    {
        var ids = UsbIds.Parse(new StringReader(Sample));
        Assert.Equal(2, ids.VendorCount);
        Assert.Equal("MediaTek Inc.", ids.Vendor(0x0E8D));
        Assert.Equal("MT65xx Preloader", ids.Device(0x0E8D, 0x2000));
        Assert.Equal("Gobi Wireless Modem (QDL mode)", ids.Device(0x05C6, 0x9008));
        Assert.Null(ids.Device(0x05C6, 0x0001));   // "C 03" class block must not be read as a device of Qualcomm
    }

    [Fact]
    public void Describes_instance_and_hardware_ids()
    {
        var ids = UsbIds.Parse(new StringReader(Sample));
        Assert.Equal("MediaTek Inc. · MT65xx Preloader", ids.Describe(@"USB\VID_0E8D&PID_2000\5&1A2B&0&3"));
        Assert.Equal("Qualcomm, Inc.", ids.Describe(@"USB\VID_05C6&PID_F00D"));   // unknown product: vendor only
        Assert.Null(ids.Describe(@"USB\VID_FFFF&PID_0001"));
        Assert.Null(ids.Describe(@"PCI\VEN_8086&DEV_A0E8"));
        Assert.Null(ids.Describe(null));
    }

    [Fact]
    public void The_embedded_list_is_loaded_and_knows_the_flash_modes()
    {
        Assert.True(UsbIds.Default.VendorCount > 3000);
        Assert.Equal("MediaTek Inc. · MT65xx Preloader", UsbIds.Default.Describe(@"USB\VID_0E8D&PID_2000"));
        Assert.StartsWith("Qualcomm", UsbIds.Default.Describe(@"USB\VID_05C6&PID_9008"), StringComparison.Ordinal);
    }
}

public sealed class VaultTests
{
    private static VaultPackage Pkg(string name, VaultSignature sig, DateTime at, params string[] ids) =>
        new(name, name, at, sig, ids, [new VaultFile("x.inf", "aa"), new VaultFile("sub/x.sys", "bb"), new VaultFile("readme.txt", "cc")]);

    [Theory]
    [InlineData("SP Flash Tool MTK", true)]
    [InlineData("تعريف هواوي (2)", true)]
    [InlineData("qc_9008-v2.1", true)]
    [InlineData("", false)]
    [InlineData(" lead", false)]
    [InlineData("trail ", false)]
    [InlineData(".hidden", false)]
    [InlineData("a..b", false)]
    [InlineData(@"..\Windows", false)]
    [InlineData("a/b", false)]
    [InlineData("a:b", false)]
    [InlineData("_Inbox", false)]
    [InlineData("_INBOX", false)]
    public void Only_safe_names_are_accepted(string name, bool ok) => Assert.Equal(ok, Vault.IsValidName(name));

    [Fact]
    public void Null_and_over_long_names_are_refused()
    {
        Assert.False(Vault.IsValidName(null));
        Assert.False(Vault.IsValidName(new string('a', 61)));
        Assert.True(Vault.IsValidName(new string('a', 60)));
    }

    [Fact]
    public void Free_names_are_valid_cleaned_and_unique()
    {
        Assert.Equal("SP Flash", Vault.FreeName("SP Flash", []));
        Assert.Equal("SP Flash (2)", Vault.FreeName("SP Flash", ["sp flash"]));
        Assert.Equal("SP Flash (3)", Vault.FreeName("SP Flash", ["SP Flash", "SP Flash (2)"]));
        Assert.Equal("package", Vault.FreeName("...", []));
        Assert.Equal("_Inbox (2)", Vault.FreeName("_Inbox", []));
        foreach (var w in new[] { @"..\..\Windows", "a/b:c*d?", ".x.", "name. ", new string('x', 80) + ".", "  ", "ملف تعريف" })
        {
            string n = Vault.FreeName(w, []);
            Assert.True(Vault.IsValidName(n), w + " -> " + n);
            Assert.False(n.EndsWith('.') || n.EndsWith(' '), n);
        }
    }

    [Fact]
    public void The_weakest_inf_decides_the_package_signature()
    {
        Assert.Equal(VaultSignature.Whql, Vault.Weakest([VaultSignature.Whql, VaultSignature.Whql]));
        Assert.Equal(VaultSignature.Vendor, Vault.Weakest([VaultSignature.Whql, VaultSignature.Vendor]));
        Assert.Equal(VaultSignature.NotSigned, Vault.Weakest([VaultSignature.Whql, VaultSignature.NotSigned, VaultSignature.Vendor]));
        Assert.Equal(VaultSignature.NotSigned, Vault.Weakest([]));
    }

    [Fact]
    public void An_intact_package_has_no_differences()
    {
        var p = Pkg("a", VaultSignature.Vendor, DateTime.Now, @"USB\VID_0E8D&PID_2000");
        var now = new Dictionary<string, string> { ["x.inf"] = "AA", ["sub/x.sys"] = "bb", ["readme.txt"] = "cc", ["notes.pdf"] = "dd" };
        Assert.Empty(Vault.Differences(p, now));   // hash case does not matter; a new harmless file is not a change
    }

    [Fact]
    public void Changed_missing_and_new_active_files_are_reported()
    {
        var p = Pkg("a", VaultSignature.Vendor, DateTime.Now, @"USB\VID_0E8D&PID_2000");
        var now = new Dictionary<string, string> { ["x.inf"] = "aa", ["sub/x.sys"] = "ff", ["evil.dll"] = "01", ["SUB/new.SYS"] = "02" };
        var d = Vault.Differences(p, now);
        Assert.Contains("تغيّر: sub/x.sys", d);
        Assert.Contains("ناقص: readme.txt", d);
        Assert.Contains("ملف جديد: evil.dll", d);
        Assert.Contains("ملف جديد: SUB/new.SYS", d);
        Assert.Equal(4, d.Count);
    }

    [Fact]
    public void Covering_matches_by_device_and_prefers_signed_then_newest()
    {
        var old = Pkg("old", VaultSignature.Vendor, new DateTime(2026, 1, 1), @"USB\VID_0E8D&PID_2000");
        var newer = Pkg("newer", VaultSignature.Vendor, new DateTime(2026, 6, 1), @"USB\VID_0E8D&PID_2000&MI_00");
        var unsigned = Pkg("unsigned", VaultSignature.NotSigned, new DateTime(2026, 12, 1), @"USB\VID_0E8D&PID_2000");
        var whql = Pkg("whql", VaultSignature.Whql, new DateTime(2025, 1, 1), @"USB\VID_0E8D&PID_2000");
        var other = Pkg("other", VaultSignature.Whql, DateTime.Now, @"USB\VID_0E8D&PID_20001", @"USB\VID_05C6&PID_9008");
        var m = new VaultManifest(1, [old, newer, unsigned, whql, other]);

        var hit = Vault.Covering(m, Alyman.Core.Pc.AutoHeal.Keys([@"USB\VID_0E8D&PID_2000&REV_0100"]));
        Assert.Equal(["whql", "newer", "old", "unsigned"], hit.Select(p => p.Name));   // PID_20001 is not PID_2000
        Assert.Empty(Vault.Covering(m, []));
    }

    [Fact]
    public void With_replaces_by_name_and_without_removes()
    {
        var a = Pkg("A", VaultSignature.Vendor, DateTime.Now, "x");
        var m = Vault.With(Vault.With(VaultManifest.Empty, a), Pkg("a", VaultSignature.Whql, DateTime.Now, "y"));
        Assert.Single(m.Packages);
        Assert.Equal(VaultSignature.Whql, m.Packages[0].Signature);
        Assert.Empty(Vault.Without(m, "A").Packages);
        Assert.Empty(VaultManifest.Empty.Packages);   // the shared empty manifest was not changed
    }
}
