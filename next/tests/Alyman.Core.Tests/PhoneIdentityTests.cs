using Alyman.Core.Devices;
using Alyman.Core.Phone;

namespace Alyman.Core.Tests;

public sealed class PhoneIdentityTests
{
    [Fact]
    public void Samsung_download_mode_tells_its_model_firmware_and_region()
    {
        var id = PhoneIdentify.FromDvif("junk@#MODEL=SM-S948B;VER=S948BXXU1AZA1/S948BOXM1AZA1;VENDOR=SAMSUNG;SALES=EUX;UN=R5CX30XYZ;#@tail")!;
        Assert.Equal("SM-S948B", id.Model);
        Assert.Equal("download", id.Source);
        Assert.Contains("S948BXXU1AZA1/S948BOXM1AZA1", id.Extra, StringComparison.Ordinal);
        Assert.Contains("EUX", id.Extra, StringComparison.Ordinal);
        Assert.Empty(id.Note);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("@#VER=X;#@")]                      // no model
    [InlineData("@#MODEL=<script>;#@")]             // nothing odd is ever shown
    public void A_dvif_answer_without_a_clean_model_gives_nothing(string? text) => Assert.Null(PhoneIdentify.FromDvif(text));

    [Fact]
    public void Dvif_keys_are_read_in_any_case_and_the_first_one_wins()
    {
        var v = PhoneIdentify.ParseDvif("model=SM-A546E;MODEL=SM-XXXX;sales=TUR");
        Assert.Equal("SM-A546E", v["MODEL"]);
        Assert.Equal("TUR", v["SALES"]);
    }

    [Fact]
    public void Fastboot_gives_the_code_name_and_usb_the_name_the_phone_sends()
    {
        Assert.Equal(("garnet", "fastboot"), (PhoneIdentify.FromFastboot("garnet")!.Model, PhoneIdentify.FromFastboot("garnet")!.Source));
        Assert.Null(PhoneIdentify.FromFastboot(""));
        Assert.Equal("Pixel 8", PhoneIdentify.FromUsbName("Pixel_8")!.Model);
        Assert.Null(PhoneIdentify.FromUsbName(null));
    }

    [Fact]
    public void A_locked_samsung_says_how_to_read_its_model_without_unlocking()
    {
        string note = PhoneIdentify.NoteFor(PhoneModes.Identify(@"USB\VID_04E8&PID_6860\R5CX30ABCDE"));
        Assert.Contains("اقرأ الموديل", note, StringComparison.Ordinal);
        Assert.Contains("رقم الشريحة", PhoneIdentify.NoteFor(PhoneModes.Identify(@"USB\VID_0E8D&PID_0003\5&1")), StringComparison.Ordinal);
        Assert.Contains("Odin", PhoneIdentify.NoteFor(PhoneModes.Identify(@"USB\VID_04E8&PID_685D\X")), StringComparison.Ordinal);
        Assert.Empty(PhoneIdentify.NoteFor(null));
    }

    [Theory]
    [InlineData(@"USB\VID_04E8&PID_6860\R5CX30ABCDE", "R5CX30ABCDE")]
    [InlineData(@"USB\VID_04E8&PID_6860&MI_01\7&2a1b&0&0001", "")]   // an interface: Windows' own made-up ID
    [InlineData(@"USB\VID_04E8&PID_6860\", "")]
    [InlineData(null, "")]
    public void The_serial_is_the_phones_own_only(string? id, string serial) => Assert.Equal(serial, PhoneIdentify.SerialOf(id));

    [Theory]
    [InlineData("SAMSUNG_Android")]
    [InlineData("SAMSUNG Android")]
    public void Samsungs_generic_usb_name_is_not_taken_for_a_model(string bus) =>
        Assert.Empty(PhoneNames.Model(bus, "SAMSUNG Mobile USB Composite Device"));

    [Fact]
    public void A_locked_samsung_tells_its_model_on_the_modem_port_and_the_imei_is_not_kept()
    {
        string[] answer =
        [
            "AT+DEVCONINFO",
            "+DEVCONINFO: MN(SM-S948B);BASE(SLP);VER(S948BXXU1AZA1/S948BOXM1AZA1/S948BXXU1AZA1/S948BXXU1AZA1);HIDVER(S948BXXU1AZA1/S948BOXM1AZA1/S948BXXU1AZA1/S948BXXU1AZA1);MNC();MCC();PRD(TUR);;OMCCODE();SN(R5CX30XYZ);IMEI(350000000000000);UN(ABC);PN();CON(AT,MTP);LOCK(NONE);LIMIT(FALSE);SDP(RUNTIME);HVID(Data:196609);USER(OWNER)",
            "OK",
        ];
        var id = PhoneIdentify.FromDevconinfo(answer)!;
        Assert.Equal("SM-S948B", id.Model);
        Assert.Equal("modem", id.Source);
        Assert.Contains("TUR", id.Extra, StringComparison.Ordinal);
        Assert.DoesNotContain("350000000000000", id.Extra, StringComparison.Ordinal);
        Assert.Null(PhoneIdentify.FromDevconinfo(["ERROR"]));
        Assert.Null(PhoneIdentify.FromDevconinfo(null));
    }

    [Theory]
    [InlineData("SM-A546E")]
    [InlineData("+CGMM: \"RMX3941\"")]
    public void The_standard_model_query_is_read_too(string line) =>
        Assert.Matches("^(SM-A546E|RMX3941)$", PhoneIdentify.FromCgmm(["AT+CGMM", line, "OK"])!.Model);

    [Fact]
    public void A_model_query_answered_with_an_error_gives_nothing() =>
        Assert.Null(PhoneIdentify.FromCgmm(["AT+CGMM", "+CME ERROR: 4", "ERROR"]));

    [Fact]
    public void What_windows_keeps_prefers_the_model_number()
    {
        var a = PhoneIdentify.FromWindows("SM-S928B", "Galaxy S24 Ultra", "Abu Zain S24")!;
        Assert.Equal(("SM-S928B", "Galaxy S24 Ultra", "windows"), (a.Model, a.Extra, a.Source));
        Assert.Equal("Galaxy S24 Ultra", PhoneIdentify.FromWindows("", "Galaxy S24 Ultra", "")!.Model);
        Assert.Equal(("Galaxy A54 5G", "mtp"), (PhoneIdentify.FromWindows(null, null, "Galaxy A54 5G")!.Model, PhoneIdentify.FromWindows(null, null, "Galaxy A54 5G")!.Source));
        Assert.Null(PhoneIdentify.FromWindows(null, "", null));
    }
}
