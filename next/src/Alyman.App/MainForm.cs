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
    private readonly UpdateService _updates;
    private readonly CancellationTokenSource _closing = new();
    private readonly System.Windows.Forms.Timer _usbTimer = new() { Interval = 1200 };
    private string _lastUsb = string.Empty;
    private bool _usbBusy;
    /// <summary>0 while this start is a new version on trial that has not yet shown its page; 1 otherwise.</summary>
    private int _confirmed;

    /// <param name="onTrial">
    /// True only when this start is a new version on trial (Updater.Startup said so). Only then does the page's
    /// first message confirm it: an update staged during this run must keep its own trial marker.
    /// </param>
    public MainForm(bool onTrial)
    {
        _confirmed = onTrial ? 0 : 1;
        Text = "ALYMAN TOOL — اليمان للاتصالات";
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        MinimumSize = new Size(980, 640);
        Size = new Size(1240, 800);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(0x0B, 0x0D, 0x12);    // the page's dark background: no white flash before it loads
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Controls.Add(_web);
        _updates = new UpdateService(s => PostFromAnyThread(System.Text.Json.JsonSerializer.Serialize(new { ev = "update", data = s }, Bridge.Json)));
        _bridge = new Bridge(AppContext.BaseDirectory, PostFromAnyThread, () => BeginInvoke(Restart), _updates);
        _usbTimer.Tick += async (_, _) => await PollUsbAsync().ConfigureAwait(true);
        Load += async (_, _) => await StartAsync().ConfigureAwait(true);
        FormClosing += (_, _) => { _usbTimer.Stop(); _closing.Cancel(); };
    }

    /// <summary>
    /// The title bar in the sidebar's near-black with gold text and a gold edge, so the window reads as one piece:
    /// Windows 11 takes the exact colours, Windows 10 (20H1 and later) its dark title bar. Older Windows ignore both.
    /// </summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // COLORREF is 0x00BBGGRR: caption #12161F, text #F0D78C, edge #A8841F
        int dark = 1, caption = 0x001F1612, text = 0x008CD7F0, edge = 0x001F84A8;
        _ = NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.UseImmersiveDarkMode, ref dark, sizeof(int));
        _ = NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.CaptionColor, ref caption, sizeof(int));
        _ = NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.BorderColor, ref edge, sizeof(int));
        _ = NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.TextColor, ref text, sizeof(int));
    }

    /// <summary>Asks the copy that is already open to come to the front (see <see cref="WndProc"/>).</summary>
    internal static void WakeOpenCopy()
    {
        if (ShowMessage == 0) return;
        _ = NativeMethods.AllowSetForegroundWindow(NativeMethods.AsfwAny);    // let the open copy take the foreground
        _ = NativeMethods.PostMessage(NativeMethods.HwndBroadcast, ShowMessage, IntPtr.Zero, IntPtr.Zero);
    }

    private static readonly int ShowMessage = NativeMethods.RegisterWindowMessage("ALYMAN-TOOL-show-the-open-copy");

    protected override void WndProc(ref Message m)
    {
        if (ShowMessage != 0 && m.Msg == ShowMessage)
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
            AppLog.Info("انطلب فتح البرنامج مرة تانية، رجعت النافذة المفتوحة لقدّام");
            return;
        }
        base.WndProc(ref m);
    }

    private static class NativeMethods
    {
        public const int UseImmersiveDarkMode = 20, BorderColor = 34, CaptionColor = 35, TextColor = 36;
        public static readonly IntPtr HwndBroadcast = new(0xFFFF);
        public const int AsfwAny = -1;

#pragma warning disable SYSLIB1054 // one plain call; LibraryImport would need unsafe code for the whole project
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern int RegisterWindowMessage(string name);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool AllowSetForegroundWindow(int processId);
#pragma warning restore SYSLIB1054
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _usbTimer.Dispose(); _closing.Dispose(); _web.Dispose(); _bridge.Dispose(); _updates.Dispose(); }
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
            AppLog.Error("WebView2 غير مثبّت");
            // nothing to install by hand: the program fetches Microsoft's own installer, checks its signature and runs it
            if (await WebView2Setup.OfferAsync(this).ConfigureAwait(true) && AppUpdate.ExePath is not null) { Restart(); return; }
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
        _ = Task.Run(() => _updates.RunAsync(_closing.Token));
        // adb and fastboot: fetched from Google by the program itself when missing, and kept up to date once a week
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), _closing.Token).ConfigureAwait(false);
                if (await PlatformToolsStore.EnsureAsync(AppContext.BaseDirectory, new AppLogJob("أدوات ADB: "), force: false, _closing.Token).ConfigureAwait(false))
                    PostFromAnyThread(System.Text.Json.JsonSerializer.Serialize(new { ev = "tools", data = new { ready = true } }, Bridge.Json));
            }
            catch (OperationCanceledException) { }
        });
        // the desktop icon: the shell objects want an STA thread, and this must never hold up the window
        if (AppUpdate.ExePath is { } exe)
        {
            var t = new Thread(() =>
            {
                string done = DesktopShortcut.Ensure(exe);
                if (done.Length > 0) AppLog.Info(done);
            }) { IsBackground = true, Name = "desktop-shortcut" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }

    /// <summary>Starts the (already updated) exe again and closes this window.</summary>
    internal void Restart()
    {
        if (AppUpdate.ExePath is not { } exe) return;
        AppLog.Info("إعادة تشغيل لتفعيل التحديث");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, Arguments = SingleInstance.RestartArg })?.Dispose();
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
        // the page is up and talking: a new version on trial has proved it starts
        if (Interlocked.Exchange(ref _confirmed, 1) == 0 && AppUpdate.ExePath is { } exe && Updater.Confirm(exe))
            AppLog.Info("النسخة الجديدة اشتغلت بنجاح، حُذفت النسخة السابقة");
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

    /// <summary>Drops of each phone's link, seen across scans (see LinkWatch).</summary>
    private readonly Alyman.Core.Devices.LinkWatch _links = new();

    /// <summary>
    /// Pushes the USB list to the page whenever it changes (a phone plugged, unplugged or switched mode). On a change
    /// it also sends each phone's link verdict (speed, hub, drops) and the phones whose kept driver Windows swapped.
    /// </summary>
    private async Task PollUsbAsync()
    {
        if (_usbBusy) return;
        _usbBusy = true;
        try
        {
            var list = await Task.Run(UsbScanner.Scan, _closing.Token).ConfigureAwait(true);
            var now = DateTime.UtcNow;
            var phones = list.Where(d => d.Phone is not null).ToList();
            _links.Observe(now, phones.Select(d => d.InstanceId));
            string json = System.Text.Json.JsonSerializer.Serialize(new { ev = "usb", data = list }, Bridge.Json);
            if (json == _lastUsb) return;
            _lastUsb = json;
            Post(json);

            var (links, swapped) = await Task.Run(() =>
            {
                UsbLinkReader.Keep(phones.Select(p => p.InstanceId));
                // a phone maker's keyboard, mouse, monitor hub or camera is no phone: when any part of a device is a
                // peripheral (or the device is a hub), none of its parts gets a cable verdict
                var notPhones = UsbLinkReader.NotPhones(phones.Select(p => p.InstanceId));
                var l = phones.Where(p => Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(p.InstanceId) is { } k && !notPhones.Contains(k)).Select(p =>
                {
                    string? key = Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(p.InstanceId);
                    var v = Alyman.Core.Devices.UsbLinkAdvice.Judge(UsbLinkReader.Read(p.InstanceId),
                        Alyman.Core.Devices.UsbLinkAdvice.ExpectsHighSpeed(p.Phone), key is null ? 0 : _links.Drops(key, now));
                    return new { p.InstanceId, v.Level, v.Chip, v.Advice };
                }).ToList();
                return (l, GuardStore.Observe(AppContext.BaseDirectory, list));
            }, _closing.Token).ConfigureAwait(true);
            // who each phone is (model), read without unlocking it: the USB name, Samsung Download mode, or fastboot
            var idents = await PhoneIdentityReader.ReadAsync(AppContext.BaseDirectory, phones, _closing.Token).ConfigureAwait(true);
            Post(System.Text.Json.JsonSerializer.Serialize(new
            {
                ev = "ident",
                data = idents.Select(kv => new { instanceId = kv.Key, kv.Value.Model, kv.Value.Extra, kv.Value.Source, kv.Value.Note }).ToList(),
            }, Bridge.Json));
            int failed = list.Count(d => Alyman.Core.Devices.UsbLinkAdvice.IsFailedLink(d.InstanceId));
            Post(System.Text.Json.JsonSerializer.Serialize(new { ev = "link", data = new { links, failed } }, Bridge.Json));
            Post(System.Text.Json.JsonSerializer.Serialize(new { ev = "guard", data = swapped.Select(Bridge.GuardJson).ToList() }, Bridge.Json));
        }
        catch (OperationCanceledException) { }
        catch (System.Management.ManagementException) { }
        catch (System.Runtime.InteropServices.COMException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("مراقبة USB: " + e.Message); }
        finally { _usbBusy = false; }
    }
}
