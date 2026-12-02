using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Alyman.Core.Updates;

namespace Alyman.Windows.Tests;

public sealed class UpdaterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "alyman-upd-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly byte[] NewExe = "new version bytes"u8.ToArray();
    private static readonly Uri Feed = new("https://updates.example/latest.json");

    public UpdaterTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Exe, "old version");
    }

    private string Exe => Path.Combine(_dir, "ALYMAN.exe");

    public void Dispose()
    {
        _key.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private sealed class Fake(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(answer(r.RequestUri!));
    }

    private Updater Make(string version = "11.1.0", byte[]? served = null, string? hash = null, ECDsa? signer = null)
    {
        hash ??= Convert.ToHexString(SHA256.HashData(NewExe)).ToLowerInvariant();
        long size = NewExe.Length;
        string sig = Convert.ToBase64String((signer ?? _key).SignData(UpdateManifest.SignedBytes(version, hash, size), HashAlgorithmName.SHA256));
        string json = JsonSerializer.Serialize(new { version, url = "https://updates.example/ALYMAN.exe", sha256 = hash, size, notes = "n", signature = sig });
        var handler = new Fake(u => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = u.AbsolutePath.EndsWith(".json", StringComparison.Ordinal) ? new StringContent(json) : new ByteArrayContent(served ?? NewExe),
        });
        return new Updater(Feed, _key.ExportSubjectPublicKeyInfo(), Exe, new Version(11, 0, 0, 0), handler);
    }

    [Fact]
    public async Task A_good_update_is_swapped_in()
    {
        using var u = Make();
        var s = await u.CheckAndStageAsync(CancellationToken.None);
        Assert.Equal("11.1.0", s!.Version);
        Assert.Equal(NewExe, await File.ReadAllBytesAsync(Exe));
        Assert.Equal("old version", await File.ReadAllTextAsync(Exe + ".old"));
        Assert.False(File.Exists(Exe + ".download"));
        Updater.CleanUp(Exe);
        Assert.False(File.Exists(Exe + ".old"));
    }

    [Fact]
    public async Task Tampered_file_wrong_key_or_old_version_change_nothing()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        foreach (var u in new[]
        {
            Make(served: "new versioN bytes"u8.ToArray()),      // same size, different bytes: hash differs
            Make(served: "evil"u8.ToArray()),                   // wrong size
            Make(signer: other),                                // not our key
            Make(version: "11.0.0"),                            // not newer
        })
        {
            using (u) Assert.Null(await u.CheckAndStageAsync(CancellationToken.None));
            Assert.Equal("old version", await File.ReadAllTextAsync(Exe));
            Assert.False(File.Exists(Exe + ".old"));
            Assert.False(File.Exists(Exe + ".download"));
        }
    }
}
