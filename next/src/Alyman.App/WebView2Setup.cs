using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>
/// The page needs Microsoft Edge WebView2. Windows 11 has it; a fresh Windows 10 (LTSC above all) may not. Then the
/// program fetches Microsoft's own Evergreen bootstrapper, checks that Microsoft signed it and Windows trusts it,
/// and runs it silently: nothing to download or install by hand.
/// </summary>
internal static partial class WebView2Setup
{
    /// <summary>Microsoft's permanent link to the Evergreen Bootstrapper.</summary>
    private static readonly Uri Bootstrapper = new("https://go.microsoft.com/fwlink/p/?LinkId=2124703");
    private const long MaxBytes = 20L * 1024 * 1024;

    [GeneratedRegex(@"(^|,)\s*O=Microsoft Corporation\s*(,|$)", RegexOptions.CultureInvariant)]
    private static partial Regex MicrosoftOrg();

    private static bool MicrosoftHost(Uri? u) =>
        u is { Scheme: "https" } && (u.Host.Equals("microsoft.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>Asks, installs, and says how it went. True when WebView2 is installed now.</summary>
    public static async Task<bool> OfferAsync(IWin32Window owner)
    {
        var answer = MessageBox.Show(owner,
            "مكوّن العرض Microsoft Edge WebView2 مش موجود على هالكمبيوتر، والبرنامج بيحتاجه ليفتح واجهته.\n\nبنزّله وبثبّته لحالي من موقع مايكروسوفت الرسمي (بفحص توقيعه أول)؟\nبياخد دقيقة أو اتنين وبدّه إنترنت.",
            "ALYMAN", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        if (answer != DialogResult.Yes) return false;

        using var wait = new Form
        {
            Text = "ALYMAN", Width = 460, Height = 140, FormBorderStyle = FormBorderStyle.FixedDialog, ControlBox = false,
            StartPosition = FormStartPosition.CenterScreen, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true, ShowInTaskbar = true,
        };
        wait.Controls.Add(new Label { Text = "عم نزّل مكوّن العرض WebView2 من مايكروسوفت وثبّته… لا تسكّر البرنامج", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });
        wait.Show(owner);
        string? error;
        try { error = await InstallAsync().ConfigureAwait(true); }
        finally { wait.Close(); }

        MessageBox.Show(owner, error is null ? "تثبّت مكوّن WebView2. البرنامج رح يفتح هلّق." : "ما قدرت ثبّت WebView2: " + error + "\n\nجرّب مرة تانية لما يكون في إنترنت.",
            "ALYMAN", MessageBoxButtons.OK, error is null ? MessageBoxIcon.Information : MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1,
            MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        return error is null;
    }

    /// <summary>Null on success, else why not (in Arabic).</summary>
    private static async Task<string?> InstallAsync()
    {
        string dir = Path.Combine(Path.GetTempPath(), "alyman-webview2-" + Guid.NewGuid().ToString("N")[..8]);
        string exe = Path.Combine(dir, "MicrosoftEdgeWebview2Setup.exe");
        Directory.CreateDirectory(dir);
        try
        {
            // the client's own limit ends with the headers: this one also covers the file itself
            using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
            using (var http = new HttpClient())
            using (var r = await http.GetAsync(Bootstrapper, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
            {
                if (!MicrosoftHost(r.RequestMessage?.RequestUri)) return "الرابط حوّل لموقع مش تبع مايكروسوفت";
                r.EnsureSuccessStatusCode();
                if (r.Content.Headers.ContentLength > MaxBytes) return "الملف أكبر من المتوقع";
                await using var src = await r.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
                await using var dst = new FileStream(exe, FileMode.Create, FileAccess.Write, FileShare.None);
                var buf = new byte[81920];
                long total = 0;
                int n;
                while ((n = await src.ReadAsync(buf, limit.Token).ConfigureAwait(false)) > 0)
                {
                    total += n;
                    if (total > MaxBytes) return "الملف أكبر من المتوقع";
                    await dst.WriteAsync(buf.AsMemory(0, n), limit.Token).ConfigureAwait(false);
                }
            }
            // held open while it is checked and run: %TEMP% is writable by every program of this user
            using var held = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
            string subject;
            try
            {
#pragma warning disable SYSLIB0057 // only the signer's subject is read; Windows checks the signature itself just below
                using var cert = X509Certificate.CreateFromSignedFile(exe);
#pragma warning restore SYSLIB0057
                subject = cert.Subject;
            }
            catch (CryptographicException) { return "الملف مش موقّع"; }
            if (!MicrosoftOrg().IsMatch(subject)) return "الملف مش موقّع من مايكروسوفت";
            if (!CatalogSignature.TrustedFile(exe)) return "توقيع مايكروسوفت عليه مش موثوق";

            using var p = Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "/silent", "/install" }, UseShellExecute = false });
            if (p is null) return "ما قدرت شغّل برنامج التثبيت";
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return "التثبيت طوّل كتير"; }
            AppLog.Info("WebView2 setup exit code " + p.ExitCode);
            return p.ExitCode == 0 ? null : "برنامج التثبيت رجّع رمز " + p.ExitCode;
        }
        catch (HttpRequestException e) { return "ما في إنترنت لموقع مايكروسوفت (" + e.Message + ")"; }
        catch (OperationCanceledException) { return "موقع مايكروسوفت ما ردّ بالوقت"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return e.Message; }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
