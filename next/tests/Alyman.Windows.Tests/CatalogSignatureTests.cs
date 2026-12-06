using Alyman.Core;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>A real WHQL package from the Microsoft Update Catalog (MediaTek PreLoader USB VCOM, 2016).</summary>
public sealed class CatalogSignatureTests
{
    private sealed class NoLog : IJobLog { public List<string> Lines { get; } = []; public void Write(LogKind kind, string text) => Lines.Add(text); }

    private static string Dir => Path.Combine(AppContext.BaseDirectory, "Fixtures", "mtk");

    [Fact]
    public void Real_catalog_is_signed_by_the_microsoft_hardware_publisher()
    {
        string? subject = CatalogSignature.SignerSubject(Path.Combine(Dir, "cdc-acm.cat"));
        Assert.NotNull(subject);
        Assert.Contains("CN=Microsoft Windows Hardware Compatibility Publisher", subject, StringComparison.Ordinal);
        Assert.True(Core.Drivers.DriverCatalog.IsMicrosoftSigner(subject));
    }

    [Fact]
    public void A_tampered_catalog_is_refused()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "alyman-" + Guid.NewGuid().ToString("N") + ".cat");
        try
        {
            var bytes = File.ReadAllBytes(Path.Combine(Dir, "cdc-acm.cat"));
            bytes[bytes.Length / 3] ^= 0x5A;   // inside the signed content
            File.WriteAllBytes(tmp, bytes);
            Assert.Null(CatalogSignature.SignerSubject(tmp));
            Assert.False(CatalogSignature.IsMicrosoftSigned(tmp));
        }
        finally { File.Delete(tmp); }
        Assert.Null(CatalogSignature.SignerSubject(Path.Combine(Dir, "missing.cat")));
        Assert.Null(CatalogSignature.SignerSubject(Path.Combine(Dir, "cdc-acm.inf")));   // not a signature at all
    }

    [Fact]
    public void Windows_trusts_the_real_catalog_and_the_inf_that_names_the_device_is_picked()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.True(CatalogSignature.IsMicrosoftSigned(Path.Combine(Dir, "cdc-acm.cat")));
        var log = new NoLog();
        var infs = CatalogFetcher.SignedInfsFor(Dir, ["USB\\VID_0E8D&PID_2000"], log);
        Assert.Equal("cdc-acm.inf", Path.GetFileName(Assert.Single(infs)));
        Assert.Empty(CatalogFetcher.SignedInfsFor(Dir, ["USB\\VID_05C6&PID_9008"], log));   // names another device: not picked
    }
}
