using System.Security.Cryptography;
using Alyman.Windows;
using Microsoft.Web.WebView2.Core;

namespace Alyman.App;

/// <summary>
/// WebView2Loader.dll, the small file through which the window reaches Windows' browser. As a native file of the one exe,
/// .NET would unpack it into the temporary folder at every start; whoever empties that folder while ALYMAN waits beside
/// the clock takes it away, and the window can never open («Dll was not found.»). So it is carried inside the program,
/// put in ALYMAN's own folder when a page is opened, checked byte for byte, and held open so that nobody deletes it.
/// </summary>
internal static class BrowserLoader
{
    internal const string FileName = "WebView2Loader.dll";
    private static readonly object Gate = new();
    private static FileStream? _held;

    /// <summary>To be called before anything of WebView2. When no folder takes the file, WebView2 itself says what is missing.</summary>
    public static void Ready()
    {
        lock (Gate)
        {
            if (_held is not null) return;
            foreach (var root in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ALYMAN", "loader"), Path.Combine(AppContext.BaseDirectory, "Tools", "loader") })
            {
                try
                {
                    _held = Place(root);
                    CoreWebView2Environment.SetLoaderDllFolderPath(Path.GetDirectoryName(_held.Name)!);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("ملف محرك الصفحة ما انحط بـ " + root + ": " + e.Message); }
            }
        }
    }

    /// <summary>The file in a folder of its own content's name under <paramref name="root"/>, whole and held open for reading.</summary>
    internal static FileStream Place(string root)
    {
        using var inside = typeof(BrowserLoader).Assembly.GetManifestResourceStream(FileName) ?? throw new FileNotFoundException(FileName);
        byte[] want = new byte[inside.Length];
        inside.ReadExactly(want);
        string folder = Path.Combine(root, Convert.ToHexStringLower(SHA256.HashData(want))[..12]), file = Path.Combine(folder, FileName);
        if (Hold(file, want) is { } there) return there;

        Directory.CreateDirectory(folder);
        string fresh = Path.Combine(folder, Guid.NewGuid().ToString("N")[..8] + ".tmp");
        try
        {
            File.WriteAllBytes(fresh, want);
            File.Move(fresh, file, overwrite: true);
        }
        finally { File.Delete(fresh); }
        return Hold(file, want) ?? throw new IOException("في برنامج عم يغيّر " + FileName);
    }

    private static FileStream? Hold(string file, byte[] want)
    {
        FileStream s;
        try { s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        byte[] has = new byte[want.Length];
        if (s.Length == want.Length && s.ReadAtLeast(has, has.Length, throwOnEndOfStream: false) == has.Length && has.AsSpan().SequenceEqual(want)) return s;
        s.Dispose();
        return null;
    }
}
