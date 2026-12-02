using System.Reflection;
using System.Security.Cryptography;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>Wires the updater to this build: feed and key come from the release build, nothing else.</summary>
internal static class AppUpdate
{
    private static string Meta(string key) =>
        typeof(AppUpdate).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value ?? string.Empty;

    public static Version Current => typeof(AppUpdate).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>The running exe, or null when this is not the published ALYMAN.exe (a debug run).</summary>
    public static string? ExePath =>
        Environment.ProcessPath is { } p && Path.GetFileName(p).Equals("ALYMAN.exe", StringComparison.OrdinalIgnoreCase) ? p : null;

    /// <summary>The updater, or null when this build has no feed/key or does not run as ALYMAN.exe.</summary>
    public static Updater? Create()
    {
        string feed = Meta("UpdateFeed"), key = Meta("UpdateKey");
        if (ExePath is not { } exe || !Uri.TryCreate(feed, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || key.Length == 0) return null;
        byte[] spki;
        try { spki = Convert.FromBase64String(key); } catch (FormatException) { return null; }
        return new Updater(uri, spki, exe, Current);
    }

    /// <summary>
    /// ALYMAN.exe --new-update-key: makes the release key pair once, on the owner's own PC, next to the exe.
    /// The private key goes to a GitHub secret and never into the repository.
    /// </summary>
    public static void WriteNewKey()
    {
        string dir = Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory) ?? AppContext.BaseDirectory;
        using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(Path.Combine(dir, "update-private-key.txt"), Convert.ToBase64String(k.ExportPkcs8PrivateKey()));
        File.WriteAllText(Path.Combine(dir, "update-public-key.txt"), Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()));
        MessageBox.Show("تمّ إنشاء ملفّين بجانب البرنامج:\n\nupdate-private-key.txt  ← سرّي: ضعه في GitHub Secret باسم UPDATE_SIGNING_KEY ثم احذفه\nupdate-public-key.txt  ← ضعه في GitHub Variable باسم UPDATE_PUBLIC_KEY",
            "ALYMAN", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
    }
}
