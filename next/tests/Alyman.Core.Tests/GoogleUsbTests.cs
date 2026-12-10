using Alyman.Core.Drivers;

namespace Alyman.Core.Tests;

public sealed class GoogleUsbTests
{
    private const string Xml = """
        <?xml version="1.0" encoding="UTF-8" standalone="no"?>
        <sdk:sdk-addon xmlns:sdk="http://schemas.android.com/sdk/android/repo/addon2/01" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <remotePackage path="extras;google;admob_ads_sdk"><revision><major>11</major></revision>
            <archives><archive><complete><size>100</size><checksum>0000000000000000000000000000000000000000</checksum><url>admob.zip</url></complete></archive></archives></remotePackage>
          <remotePackage path="extras;google;usb_driver">
            <revision><major>13</major></revision>
            <archives>
              <archive><complete><size>5000</size><checksum>1111111111111111111111111111111111111111</checksum><url>usb_driver_r13-linux.zip</url></complete><host-os>linux</host-os></archive>
              <archive>
                <complete><size>8682039</size><checksum>08a48c39084e9443f6146c239cbd3be6f91e681b</checksum><url>usb_driver_r13-windows.zip</url></complete>
                <host-os>windows</host-os>
              </archive>
            </archives>
          </remotePackage>
        </sdk:sdk-addon>
        """;

    [Fact]
    public void The_windows_archive_of_the_usb_driver_is_read()
    {
        var a = GoogleUsbDriver.Parse(Xml);
        Assert.NotNull(a);
        Assert.Equal(new Uri("https://dl.google.com/android/repository/usb_driver_r13-windows.zip"), a.Url);
        Assert.Equal(8682039, a.Size);
        Assert.Equal(13, a.Revision);
        Assert.Equal("08a48c39084e9443f6146c239cbd3be6f91e681b", Convert.ToHexString(a.Sha1).ToLowerInvariant());
        Assert.True(GoogleUsbDriver.IsTrustedDownload(a.Url));
        Assert.Equal("google-usb-driver-r13", GoogleUsbDriver.FolderName(a.Revision));
    }

    [Theory]
    [InlineData("usb_driver_r13-windows.zip", "../../evil.zip")]                      // a path, not a file name
    [InlineData("usb_driver_r13-windows.zip", "https://evil.example/x.zip")]
    [InlineData("08a48c39084e9443f6146c239cbd3be6f91e681b", "not-a-sha1")]
    [InlineData("<size>8682039</size>", "<size>999999999</size>")]                      // over the size cap
    [InlineData("<size>8682039</size>", "<size>-5</size>")]
    [InlineData("extras;google;usb_driver", "extras;google;other")]
    public void A_tampered_or_odd_list_gives_nothing(string from, string to) =>
        Assert.Null(GoogleUsbDriver.Parse(Xml.Replace(from, to, StringComparison.Ordinal)));

    [Fact]
    public void Broken_xml_and_dtd_tricks_are_refused()
    {
        Assert.Null(GoogleUsbDriver.Parse("<not xml"));
        Assert.Null(GoogleUsbDriver.Parse("""<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file:///c:/windows/win.ini">]><x>&e;</x>"""));
    }

    [Theory]
    [InlineData("https://dl.google.com/android/repository/usb_driver_r13-windows.zip", true)]
    [InlineData("http://dl.google.com/android/repository/usb_driver_r13-windows.zip", false)]
    [InlineData("https://dl.google.com:8443/x.zip", false)]
    [InlineData("https://dl.google.com.evil.example/x.zip", false)]
    [InlineData("https://user@dl.google.com/x.zip", false)]
    public void Only_googles_download_host_is_trusted(string url, bool ok) => Assert.Equal(ok, GoogleUsbDriver.IsTrustedDownload(new Uri(url)));

    [Theory]
    [InlineData("CN=Google LLC, O=Google LLC, L=Mountain View, S=California, C=US", true)]
    [InlineData("CN=\"Google, Inc.\", O=\"Google, Inc.\", L=Mountain View, S=California, C=US", true)]
    [InlineData("CN=Google LLC, O=Google LLC Fake Ltd, C=US", false)]
    [InlineData("CN=Google LLC, O=Evil Corp, C=US", false)]
    [InlineData(null, false)]
    public void The_signer_must_be_google_itself(string? subject, bool ok) => Assert.Equal(ok, GoogleUsbDriver.IsGoogleSigner(subject));
}
