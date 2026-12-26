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

    [Fact]
    public void Any_trusted_key_may_sign()
    {
        using var backup = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] main = _key.ExportSubjectPublicKeyInfo(), spare = backup.ExportSubjectPublicKeyInfo();
        string bySpare = Convert.ToBase64String(backup.SignData(UpdateManifest.SignedBytes("11.1.0", Hash, 1000), HashAlgorithmName.SHA256));
        var signedBySpare = UpdateManifest.Parse(Json(sig: bySpare))!;
        Assert.True(signedBySpare.SignedByAny([main, spare]));
        Assert.False(signedBySpare.SignedByAny([main]));
        Assert.False(signedBySpare.SignedByAny([]));
        Assert.True(UpdateManifest.Parse(Json())!.SignedByAny([spare, main]));
        Assert.False(UpdateManifest.Parse(Json())!.SignedByAny([spare, stranger.ExportSubjectPublicKeyInfo()]));
    }

    [Fact]
    public void Keys_are_read_from_the_build_setting()
    {
        using var b = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string main = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()), spare = Convert.ToBase64String(b.ExportSubjectPublicKeyInfo());

        Assert.Single(UpdateManifest.ParseKeys(main));                                   // today's single key still works
        var two = UpdateManifest.ParseKeys(main + "|" + spare);
        Assert.Equal(2, two.Count);
        Assert.Equal(_key.ExportSubjectPublicKeyInfo(), two[0]);                         // order kept: the signing key first
        Assert.Equal(2, UpdateManifest.ParseKeys($" {main} ,\n{spare}; ").Count);
        Assert.Single(UpdateManifest.ParseKeys(main + "|" + main));                      // twice counts once
        Assert.Empty(UpdateManifest.ParseKeys(null));
        Assert.Empty(UpdateManifest.ParseKeys("   "));
        Assert.Single(UpdateManifest.ParseKeys("not-base64!|" + main + "|bm90IGEga2V5"));  // junk is dropped
    }

    [Fact]
    public void Only_256_bit_ec_public_keys_count()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var rsa = RSA.Create(2048);
        byte[] good = _key.ExportSubjectPublicKeyInfo();
        Assert.True(UpdateManifest.IsPublicKey(good));
        Assert.False(UpdateManifest.IsPublicKey(p384.ExportSubjectPublicKeyInfo()));
        Assert.False(UpdateManifest.IsPublicKey(rsa.ExportSubjectPublicKeyInfo()));
        Assert.False(UpdateManifest.IsPublicKey(_key.ExportPkcs8PrivateKey()));          // a private key is never a trusted key
        Assert.False(UpdateManifest.IsPublicKey([.. good, 0]));                          // nothing may follow the key
        Assert.False(UpdateManifest.IsPublicKey(null));
        Assert.False(UpdateManifest.IsPublicKey([]));
    }

    [Fact]
    public void At_most_four_keys_are_trusted()
    {
        var many = Enumerable.Range(0, 6).Select(_ => { using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256); return Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()); });
        Assert.Equal(UpdateManifest.MaxKeys, UpdateManifest.ParseKeys(string.Join('|', many)).Count);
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

    [Fact]
    public void The_program_looks_every_hour_and_soon_again_when_there_was_no_internet()
    {
        Assert.Equal(TimeSpan.FromHours(1), UpdateSchedule.After(0));
        Assert.Equal([1, 2, 5, 15, 30, 60, 60, 60], Enumerable.Range(1, 8).Select(n => (int)UpdateSchedule.After(n).TotalMinutes));
        Assert.Equal(TimeSpan.FromHours(1), UpdateSchedule.After(int.MaxValue));
        var noon = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.FromHours(3));
        Assert.True(UpdateSchedule.IsDue(null, noon, UpdateSchedule.Every));
        Assert.False(UpdateSchedule.IsDue(noon.AddMinutes(-59), noon, UpdateSchedule.Every));
        Assert.True(UpdateSchedule.IsDue(noon.AddHours(-9), noon, UpdateSchedule.Every));       // it slept through the night
        Assert.True(UpdateSchedule.IsDue(noon.AddYears(4), noon, UpdateSchedule.Every));        // the clock was wrong before
        Assert.False(UpdateSchedule.IsDue(noon.AddHours(-1).ToUniversalTime().AddMinutes(1), noon, UpdateSchedule.Every));
    }
}
