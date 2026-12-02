using System.Security.Cryptography;
using System.Text.Json;
using Alyman.Core.Updates;

namespace Alyman.Core.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private const string Hash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    public void Dispose() => _key.Dispose();

    private string Json(string version = "11.1.0", string sha = Hash, long size = 1000, string url = "https://example.com/ALYMAN.exe", string? sig = null)
    {
        sig ??= Convert.ToBase64String(_key.SignData(UpdateManifest.SignedBytes(version, sha, size), HashAlgorithmName.SHA256));
        return JsonSerializer.Serialize(new { version, url, sha256 = sha, size, notes = "x", signature = sig });
    }

    [Fact]
    public void A_signed_manifest_is_accepted()
    {
        var m = UpdateManifest.Parse(Json())!;
        Assert.True(m.SignatureValid(_key.ExportSubjectPublicKeyInfo()));
        Assert.True(m.IsNewerThan(new Version(11, 0, 0, 0)));
        Assert.False(m.IsNewerThan(new Version(11, 1, 0)));
        Assert.False(m.IsNewerThan(new Version(12, 0, 0)));
    }

    [Fact]
    public void Changing_the_version_or_the_hash_breaks_the_signature()
    {
        string sig = Convert.ToBase64String(_key.SignData(UpdateManifest.SignedBytes("11.1.0", Hash, 1000), HashAlgorithmName.SHA256));
        var pub = _key.ExportSubjectPublicKeyInfo();
        Assert.False(UpdateManifest.Parse(Json(version: "99.0.0", sig: sig))!.SignatureValid(pub));
        Assert.False(UpdateManifest.Parse(Json(sha: new string('a', 64), sig: sig))!.SignatureValid(pub));
        Assert.False(UpdateManifest.Parse(Json(size: 999, sig: sig))!.SignatureValid(pub));
    }

    [Fact]
    public void Another_key_is_refused()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.False(UpdateManifest.Parse(Json())!.SignatureValid(other.ExportSubjectPublicKeyInfo()));
        Assert.False(UpdateManifest.Parse(Json(sig: "bm90IGEgc2lnbmF0dXJl"))!.SignatureValid(_key.ExportSubjectPublicKeyInfo()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{not json")]
    public void Garbage_is_null(string? json) => Assert.Null(UpdateManifest.Parse(json));

    [Fact]
    public void Bad_fields_are_refused()
    {
        Assert.Null(UpdateManifest.Parse(Json(url: "http://example.com/ALYMAN.exe")));   // https only
        Assert.Null(UpdateManifest.Parse(Json(version: "11.1")));
        Assert.Null(UpdateManifest.Parse(Json(version: "v11.1.0")));
        Assert.Null(UpdateManifest.Parse(Json(sha: "abc")));
        Assert.Null(UpdateManifest.Parse(Json(size: 0)));
        Assert.Null(UpdateManifest.Parse(Json(sig: "")));
    }
}
