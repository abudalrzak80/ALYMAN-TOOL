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

    /// <summary>Most public keys one exe trusts: the key that signs today plus spares for a key change.</summary>
    public const int MaxKeys = 4;

    /// <summary>
    /// The public keys built into the exe: base64 SubjectPublicKeyInfo of P-256 keys, separated by '|'
    /// (',' ';' and white space work too). The first one signs today; the others are spare keys whose private
    /// halves are kept offline, so a lost or leaked signing key can be replaced without breaking updates.
    /// Anything that is not a 256-bit EC public key is dropped, and a key given twice counts once.
    /// </summary>
    public static IReadOnlyList<byte[]> ParseKeys(string? text)
    {
        var keys = new List<byte[]>();
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8 * 1024) return keys;
        foreach (var part in text.Split(['|', ',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (keys.Count == MaxKeys) break;
            byte[] spki;
            try { spki = Convert.FromBase64String(part); } catch (FormatException) { continue; }
            if (!IsPublicKey(spki) || keys.Exists(k => k.AsSpan().SequenceEqual(spki))) continue;
            keys.Add(spki);
        }
        return keys;
    }

    /// <summary>True for exactly one 256-bit EC public key (SubjectPublicKeyInfo) and nothing after it.</summary>
    public static bool IsPublicKey(byte[]? spki)
    {
        if (spki is null || spki.Length is < 32 or > 512) return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out int read);
            return read == spki.Length && key.KeySize == 256;
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>True when any of the trusted keys made the signature.</summary>
    public bool SignedByAny(IEnumerable<byte[]> trustedKeys)
    {
        ArgumentNullException.ThrowIfNull(trustedKeys);
        return trustedKeys.Any(SignatureValid);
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
