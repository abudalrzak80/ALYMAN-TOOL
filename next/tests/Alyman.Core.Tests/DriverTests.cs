using Alyman.Core.Drivers;

namespace Alyman.Core.Tests;

public class PnpUtilTests
{
    [Fact]
    public void Reads_english_output()
    {
        var l = PnpUtil.ParseEnumDrivers(new[]
        {
            "Microsoft PnP Utility", "",
            "Published Name:     oem0.inf", "Original Name:      prnms009.inf", "Provider Name:      Microsoft", "Class Name:         Printers",
            "Class GUID:         {4d36e979-e325-11ce-bfc1-08002be10318}", "Driver Version:     06/21/2006 10.0.19041.1", "Signer Name:        Microsoft Windows", "",
            "Published Name:     oem5.inf", "Original Name:      ssudmdm.inf", "Provider Name:      SAMSUNG Electronics Co., Ltd.", "Class Name:         Modems",
            "Class GUID:         {4d36e96d-e325-11ce-bfc1-08002be10318}", "Driver Version:     09/21/2022 2.17.16.0", "Signer Name:        Microsoft Windows Hardware Compatibility Publisher",
        });
        Assert.Equal(2, l.Count);
        Assert.Equal(new DriverPackage("oem5.inf", "ssudmdm.inf", "SAMSUNG Electronics Co., Ltd.", "Modems", "2.17.16.0"), l[1]);
        Assert.Equal("10.0.19041.1", l[0].Version);
    }

    [Fact]
    public void Reads_turkish_output()
    {
        var l = PnpUtil.ParseEnumDrivers(new[]
        {
            "Microsoft PnP Yardımcı Programı", "",
            "Yayımlanan Ad:      oem12.inf", "Özgün Ad:           android_winusb.inf", "Sağlayıcı Adı:      Google, Inc.", "Sınıf Adı:          AndroidUsbDeviceClass",
            "Sınıf GUID'si:      {3f966bd9-fa04-4ec5-991c-d326973b5128}", "Sürücü Sürümü:      28.08.2014 11.0.0.0", "İmzalayan Adı:      Microsoft Windows Hardware Compatibility Publisher",
        });
        var p = Assert.Single(l);
        Assert.Equal("Google, Inc.", p.Provider);
        Assert.Equal("android_winusb.inf", p.Original);
        Assert.Equal("11.0.0.0", p.Version);
    }

    [Fact]
    public void Reads_arabic_output()
    {
        var l = PnpUtil.ParseEnumDrivers(new[]
        {
            "الاسم المنشور:      oem7.inf", "الاسم الأصلي:       cdc-acm.inf", "اسم الموفر:         MediaTek Inc.", "اسم الفئة:          Ports",
            "معرّف GUID للفئة:   {4d36e978-e325-11ce-bfc1-08002be10318}", "إصدار برنامج التشغيل: 2015/01/22 3.0.1504.0", "اسم الموقّع:        Microsoft",
        });
        var p = Assert.Single(l);
        Assert.Equal("MediaTek Inc.", p.Provider);
        Assert.Equal("3.0.1504.0", p.Version);
    }

    [Fact]
    public void Windows_11_extension_id_line_does_not_shift_the_first_four_fields()
    {
        var l = PnpUtil.ParseEnumDrivers(new[]
        {
            "Published Name:     oem40.inf", "Original Name:      qcser.inf", "Provider Name:      Qualcomm Incorporated", "Class Name:         Ports",
            "Class GUID:         {4d36e978-e325-11ce-bfc1-08002be10318}", "Extension ID:       {00000000-0000-0000-0000-000000000000}",
            "Driver Version:     03/16/2021 2.1.5.6", "Signer Name:        Microsoft Windows Hardware Compatibility Publisher",
        });
        var p = Assert.Single(l);
        Assert.Equal("qcser.inf", p.Original);
        Assert.Equal("2.1.5.6", p.Version);
    }

    [Fact]
    public void Empty_output_gives_an_empty_list() => Assert.Empty(PnpUtil.ParseEnumDrivers(Array.Empty<string>()));
}

public class DriverHealthTests
{
    private static DriverStoreSnapshot Pc(DriverPackage[]? pk = null, Dictionary<string, string>? svc = null, bool mtpInf = true, string[]? filters = null)
        => new(pk ?? Array.Empty<DriverPackage>(), svc ?? new Dictionary<string, string>(), mtpInf, filters ?? Array.Empty<string>());

    private static DriverPackage Pkg(string original, string provider) => new("oem1.inf", original, provider, "X", "1.0.0.0");

    [Fact]
    public void Always_reports_the_ten_families_in_order()
    {
        var rows = DriverHealth.Evaluate(Pc());
        Assert.Equal(new[] { "samsung", "mtk", "qc", "spd", "adb", "huawei", "apple", "mtp", "libusb", "usbdk" }, rows.Select(r => r.Key));
        Assert.All(rows.Take(7), r => Assert.False(r.Ok));
        Assert.True(rows.Single(r => r.Key == "mtp").Ok);
        Assert.All(rows.Where(r => r.Key is "libusb" or "usbdk"), r => Assert.True(r.InfoOnly));
    }

    [Fact]
    public void A_clean_shop_pc_is_all_green()
    {
        var rows = DriverHealth.Evaluate(Pc(
            new[] { Pkg("ssudmdm.inf", "SAMSUNG Electronics"), Pkg("cdc-acm.inf", "MediaTek Inc."), Pkg("qcser.inf", "Qualcomm Incorporated"),
                    Pkg("sprd_usb.inf", "Spreadtrum"), Pkg("android_winusb.inf", "Google, Inc."), Pkg("hw_usbdev.inf", "Huawei"),
                    Pkg("libusb0.inf", "libusb-win32") },
            new Dictionary<string, string> { ["Apple Mobile Device Service"] = "Running", ["UsbDk"] = "Running" }));
        Assert.All(rows, r => Assert.True(r.Ok, r.Key + ": " + r.Detail));
        Assert.Equal("خدمة Apple: Running", rows.Single(r => r.Key == "apple").Detail);
    }

    [Fact]
    public void Samsung_service_alone_counts_and_is_named()
    {
        var r = DriverHealth.Evaluate(Pc(svc: new Dictionary<string, string> { ["DG_SSUDBUS"] = "Stopped" })).Single(x => x.Key == "samsung");
        Assert.True(r.Ok);
        Assert.Equal("خدمة DG_SSUDBUS", r.Detail);
    }

    [Theory]
    [InlineData(false, new string[0], "wpdmtp.inf مفقود")]
    [InlineData(true, new[] { "SomeFilter" }, "في فلتر غريب على فئة MTP")]
    [InlineData(true, new[] { "" }, "سليم")]
    public void Mtp_needs_the_inbox_inf_and_no_class_filters(bool inf, string[] filters, string detail)
    {
        var r = DriverHealth.Evaluate(Pc(mtpInf: inf, filters: filters)).Single(x => x.Key == "mtp");
        Assert.Equal(detail, r.Detail);
        Assert.Equal(detail == "سليم", r.Ok);
    }
}
