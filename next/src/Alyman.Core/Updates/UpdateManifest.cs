using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Alyman.Core.Updates;

/// <summary>
/// latest.json, published with every release:
/// {"version":"11.1.0","url":"https://…/ALYMAN.exe","sha256":"…","size":123,"notes":"…","signature":"base64"}.
/// The signature (ECDSA P-256, SHA-256) covers version, sha256 and size, so neither the file nor the
/// version can be changed by anyone without the release key. The URL needs no signature: the hash pins the file.
/// </summary>
public sealed record UpdateManifest(string Version, string Url, string Sha256, long Size, string Notes, string Signature)
{
    private const long MaxSize = 512L * 1024 * 1024;

    /// <summary>The exact bytes that are signed.</summary>
    public static byte[] SignedBytes(string version, string sha256, long size) =>
        Encoding.UTF8.GetBytes("ALYMAN-UPDATE\n" + version + "\n" + sha256.ToLowerInvariant() + "\n" + size.ToString(CultureInfo.InvariantCulture));

    /// <summary>Reads latest.json; null when anything is missing or malformed.</summary>
    public static UpdateManifest? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 64 * 1024) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            string Get(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;
            long size = r.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var z) ? z : 0;
            var m = new UpdateManifest(Get("version"), Get("url"), Get("sha256").ToLowerInvariant(), size, Get("notes"), Get("signature"));
            bool ok = TryVersion(m.Version, out _)
                && Uri.TryCreate(m.Url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
                && m.Sha256.Length == 64 && m.Sha256.All(Uri.IsHexDigit)
                && m.Size is > 0 and <= MaxSize
                && m.Signature.Length > 0;
            return ok ? m : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>True when the signature was made by the private half of <paramref name="publicKeySpki"/>.</summary>
    public bool SignatureValid(byte[] publicKeySpki)
    {
        ArgumentNullException.ThrowIfNull(publicKeySpki);
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKeySpki, out _);
            return key.VerifyData(SignedBytes(Version, Sha256, Size), Convert.FromBase64String(Signature), HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { return false; }
    }

    /// <summary>Only a strictly newer version is offered: an old signed manifest cannot roll the app back.</summary>
    public bool IsNewerThan(Version current) => TryVersion(Version, out var v) && v > Normal(current);

    public static bool TryVersion(string? s, out Version v)
    {
        v = new Version(0, 0, 0);
        if (s is null) return false;
        var parts = s.Split('.');
        if (parts.Length != 3 || !parts.All(p => p.Length is > 0 and <= 5 && p.All(char.IsAsciiDigit))) return false;
        v = new Version(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), int.Parse(parts[2], CultureInfo.InvariantCulture));
        return true;
    }

    private static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
