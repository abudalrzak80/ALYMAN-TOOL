using System.Reflection;
using System.Security.Cryptography;
using Alyman.Core.Updates;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>Wires the updater to this build: feed and key come from the release build, nothing else.</summary>
internal static class AppUpdate
{
    private static string Meta(string key) =>
        typeof(AppUpdate).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value ?? string.Empty;

    public static Version Current => typeof(AppUpdate).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>
    /// The running exe, whatever it is called: a browser may save it as "ALYMAN (1).exe" and the update must
    /// still work. Null only when the app runs through dotnet.exe (a development run).
    /// </summary>
    public static string? ExePath =>
        Environment.ProcessPath is { } p && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && !Path.GetFileName(p).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ? p : null;

    /// <summary>True when this is a release build: it carries the update feed and key.</summary>
    public static bool IsReleaseBuild => Meta("UpdateFeed").Length > 0 && Meta("UpdateKey").Length > 0;

    /// <summary>The updater, or null when this build has no feed/key (a development build).</summary>
    public static Updater? Create()
    {
        string feed = Meta("UpdateFeed");
        var keys = UpdateManifest.ParseKeys(Meta("UpdateKey"));
        if (ExePath is not { } exe || !Uri.TryCreate(feed, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || keys.Count == 0) return null;
        return new Updater(uri, keys, exe, Current);
    }

    /// <summary>
    /// ALYMAN.exe --new-update-key / --new-backup-key: makes a key pair on the owner's own PC, next to the exe.
    /// The signing key goes to a GitHub secret; the backup key's private half goes offline (a USB stick), never
    /// to GitHub or the repository, so it still works when the signing key is lost or leaked.
    /// Existing files are never overwritten: a key that is already in use must not be lost by a second click.
    /// </summary>
    public static void WriteNewKey(bool spare)
    {
        string dir = Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory) ?? AppContext.BaseDirectory;
        string prefix = spare ? "backup" : "update";
        string priv = Path.Combine(dir, prefix + "-private-key.txt"), pub = Path.Combine(dir, prefix + "-public-key.txt");
        string text;
        MessageBoxIcon icon = MessageBoxIcon.Information;
        if (File.Exists(priv) || File.Exists(pub))
        {
            text = $"يوجد ملف مفتاح سابق بجانب البرنامج ({Path.GetFileName(priv)} أو {Path.GetFileName(pub)}).\nلم يُنشأ مفتاح جديد حتى لا يضيع القديم. انقل الملفّين أو احذفهما ثم أعد المحاولة.";
            icon = MessageBoxIcon.Warning;
        }
        else
        {
            try
            {
                using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                Write(priv, Convert.ToBase64String(k.ExportPkcs8PrivateKey()));
                Write(pub, Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show("تعذّر حفظ ملفّات المفتاح بجانب البرنامج:\n" + e.Message, "ALYMAN", MessageBoxButtons.OK, MessageBoxIcon.Error,
                    MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                return;
            }
            text = spare
                ? "تمّ إنشاء المفتاح الاحتياطي بجانب البرنامج:\n\n"
                  + "backup-public-key.txt  ← ضعه في GitHub Variable باسم UPDATE_PUBLIC_KEY_BACKUP\n"
                  + "backup-private-key.txt  ← سرّي جداً: انسخه على فلاشة تحفظها بمكان آمن، ثم احذفه من الكمبيوتر.\n"
                  + "لا تضعه في GitHub ولا ترسله لأحد. تحتاجه فقط إذا ضاع مفتاح التوقيع أو انكشف."
                : "تمّ إنشاء ملفّين بجانب البرنامج:\n\n"
                  + "update-private-key.txt  ← سرّي: ضعه في GitHub Secret باسم UPDATE_SIGNING_KEY ثم احذفه\n"
                  + "update-public-key.txt  ← ضعه في GitHub Variable باسم UPDATE_PUBLIC_KEY";
        }
        MessageBox.Show(text, "ALYMAN", MessageBoxButtons.OK, icon, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
    }

    private static void Write(string path, string text)
    {
        using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var w = new StreamWriter(f);
        w.Write(text);
    }
}
