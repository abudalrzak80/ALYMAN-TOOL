using System.Reflection;
using Alyman.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Alyman.App;

/// <summary>The one window: a WebView2 that shows the embedded page at https://app.alyman/.</summary>
internal sealed class MainForm : Form
{
    private const string Origin = "https://app.alyman";
    private const string Csp = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'none'; base-uri 'none'; form-action 'none'";

    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly Bridge _bridge;
    private readonly CancellationTokenSource _closing = new();
    private readonly System.Windows.Forms.Timer _usbTimer = new() { Interval = 1200 };
    private string _lastUsb = string.Empty;
    private bool _usbBusy;

    public MainForm()
    {
        Text = "ALYMAN TOOL — اليمان للاتصالات";
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        MinimumSize = new Size(980, 640);
        Size = new Size(1240, 800);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(0xF4, 0xF6, 0xF9);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Controls.Add(_web);
        _bridge = new Bridge(AppContext.BaseDirectory, PostFromAnyThread, () => BeginInvoke(Restart));
        _usbTimer.Tick += async (_, _) => await PollUsbAsync().ConfigureAwait(true);
        Load += async (_, _) => await StartAsync().ConfigureAwait(true);
        FormClosing += (_, _) => { _usbTimer.Stop(); _closing.Cancel(); };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _usbTimer.Dispose(); _closing.Dispose(); _web.Dispose(); _bridge.Dispose(); }
        base.Dispose(disposing);
    }

    private async Task StartAsync()
    {
        try
        {
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ALYMAN", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, data).ConfigureAwait(true);
            await _web.EnsureCoreWebView2Async(env).ConfigureAwait(true);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this, "مكوّن Microsoft Edge WebView2 غير مثبّت على هذا الكمبيوتر.\nثبّته من موقع مايكروسوفت ثم افتح البرنامج من جديد.",
                "ALYMAN", MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            Close();
            return;
        }

        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = System.Diagnostics.Debugger.IsAttached;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = System.Diagnostics.Debugger.IsAttached;

        core.AddWebResourceRequestedFilter(Origin + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += ServeEmbedded;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.WebMessageReceived += OnMessage;
        core.Navigate(Origin + "/index.html");
        _usbTimer.Start();
        _ = CheckUpdatesAsync();
    }

    /// <summary>Checks for an update now and every 6 hours while the app stays open. Silent: failures are ignored.</summary>
    private async Task CheckUpdatesAsync()
    {
        using var updater = AppUpdate.Create();
        if (updater is null) return;
        var token = _closing.Token;
        await Task.Delay(TimeSpan.FromSeconds(15), token).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(true);
        while (!token.IsCancellationRequested)
        {
            try
            {
                var staged = await Task.Run(() => updater.CheckAndStageAsync(token), token).ConfigureAwait(true);
                if (staged is not null)
                {
                    Post(System.Text.Json.JsonSerializer.Serialize(new { ev = "update", data = staged }, Bridge.Json));
                    return;
                }
            }
            catch (OperationCanceledException) { return; }
#pragma warning disable CA1031 // no network, server down, disk full…: try again later, never bother the technician
            catch (Exception) { }
#pragma warning restore CA1031
            await Task.Delay(TimeSpan.FromHours(6), token).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(true);
        }
    }

    /// <summary>Starts the (already updated) exe again and closes this window.</summary>
    internal void Restart()
    {
        if (AppUpdate.ExePath is not { } exe) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose();
        Close();
    }

    /// <summary>Serves the page from resources inside the exe; nothing is read from disk.</summary>
    private void ServeEmbedded(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri = new Uri(e.Request.Uri);
        string path = uri.AbsolutePath.TrimStart('/');
        if (path.Length == 0) path = "index.html";
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("wwwroot/" + path);
        var env = _web.CoreWebView2.Environment;
        if (stream is null)
        {
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain");
            return;
        }
        string type = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".woff2" => "font/woff2",
            _ => "application/octet-stream",
        };
        e.Response = env.CreateWebResourceResponse(stream, 200, "OK",
            $"Content-Type: {type}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: {Csp}");
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // only our own page may talk to the bridge
        if (!e.Source.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase)) return;
        if (IsDisposed || _closing.IsCancellationRequested) return;
        string json;
        try { json = e.WebMessageAsJson; } catch (ArgumentException) { return; }
        var token = _closing.Token;
        string reply = await Task.Run(() => _bridge.HandleAsync(json, token)).ConfigureAwait(true);
        Post(reply);
    }

    private void PostFromAnyThread(string json)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => Post(json)); }
        catch (InvalidOperationException) { }      // the window is closing
    }

    private void Post(string json)
    {
        if (IsDisposed || _web.CoreWebView2 is null) return;
        _web.CoreWebView2.PostWebMessageAsJson(json);
    }

    /// <summary>Pushes the USB list to the page whenever it changes (a phone plugged, unplugged or switched mode).</summary>
    private async Task PollUsbAsync()
    {
        if (_usbBusy) return;
        _usbBusy = true;
        try
        {
            var list = await Task.Run(UsbScanner.Scan, _closing.Token).ConfigureAwait(true);
            string json = System.Text.Json.JsonSerializer.Serialize(new { ev = "usb", data = list }, Bridge.Json);
            if (json != _lastUsb) { _lastUsb = json; Post(json); }
        }
        catch (OperationCanceledException) { }
        catch (System.Management.ManagementException) { }
        catch (System.Runtime.InteropServices.COMException) { }
        finally { _usbBusy = false; }
    }
}
