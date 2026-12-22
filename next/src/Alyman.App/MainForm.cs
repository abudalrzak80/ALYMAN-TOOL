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
    private readonly System.Windows.Forms.Timer _usbTimer = new() { Interval = FrontPoll };
    /// <summary>A device was plugged, unplugged or changed: Windows says so (WM_DEVICECHANGE); a scan follows shortly.</summary>
    /// A phone that plugs in sends a burst of these (each interface, each driver): one scan once the burst has settled.
    private readonly System.Windows.Forms.Timer _kick = new() { Interval = 1500 };
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _startupItem;
    // Windows says when a device changes (WM_DEVICECHANGE): the timer is only a safety net, so WMI is not asked every second
    private const int FrontPoll = 5000, BackPoll = 15000;
    /// <summary>True only for a real exit (the tray menu, an update restart): closing the window otherwise hides it.</summary>
    private bool _exiting;
    private bool _toldTray;
    /// <summary>A phone's model is still unknown because it could not be asked in the background: ask when in front.</summary>
    private bool _needProbe;
    private HashSet<string>? _seenPhones;
    private bool _kickAgain;
    private string _lastUsb = string.Empty;
    private bool _usbBusy;
    /// <summary>0 while this start is a new version on trial that has not yet shown its page; 1 otherwise.</summary>
    private int _confirmed;

    /// <param name="onTrial">
    /// True only when this start is a new version on trial (Updater.Startup said so). Only then does the page's
    /// first message confirm it: an update staged during this run must keep its own trial marker.
    /// </param>
    /// <param name="startHidden">Started at logon (--tray): straight to the icon beside the clock, no window.</param>
    public MainForm(bool onTrial, bool startHidden = false)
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
        _updates = new UpdateService(s =>
        {
            PostFromAnyThread(System.Text.Json.JsonSerializer.Serialize(new { ev = "update", data = s }, Bridge.Json));
            OnUi(RestartIfIdleInBackground);
        });
        _bridge = new Bridge(AppContext.BaseDirectory, PostFromAnyThread, () => BeginInvoke(Restart), _updates, () => (string?)Invoke(new Func<string?>(PickExe)));
        // quiet mode starts or ends: the page follows (no automatic repair or guard while a tool runs)
        ToolLauncher.Changed += () => PostFromAnyThread(System.Text.Json.JsonSerializer.Serialize(new { ev = "quiet", data = _bridge.ToolsJson() }, Bridge.Json));
        _tray = BuildTray(out _startupItem);
        _usbTimer.Tick += async (_, _) => await PollUsbAsync().ConfigureAwait(true);
        _kick.Tick += async (_, _) => { _kick.Stop(); await PollUsbAsync().ConfigureAwait(true); };
        Load += async (_, _) => await StartAsync().ConfigureAwait(true);
        // back in front: a phone that could not be asked in the background is asked now
        Activated += (_, _) => { if (_needProbe) { _lastUsb = string.Empty; Kick(); } };
        FormClosing += (_, e) =>
        {
            // the X (or Alt+F4) keeps ALYMAN running beside the clock; only the tray menu or an update really closes it
            if (!_exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideToTray(); return; }
            _usbTimer.Stop();
            _kick.Stop();
            _closing.Cancel();
            _tray.Visible = false;
        };
        if (startHidden)
        {
            WindowState = FormWindowState.Minimized;
            Shown += (_, _) => { HideToTray(quiet: true); WindowState = FormWindowState.Normal; };
        }
    }

    private NotifyIcon BuildTray(out ToolStripMenuItem startup)
    {
        var menu = new ContextMenuStrip { RightToLeft = RightToLeft.Yes };
        menu.Items.Add("افتح ALYMAN", null, (_, _) => ShowFromTray());
        var item = startup = new ToolStripMenuItem("يقلع مع ويندوز بالخلفية") { Enabled = AppUpdate.ExePath is not null };
        item.Click += async (_, _) => await ToggleStartupAsync(item).ConfigureAwait(true);
        menu.Items.Add(item);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("إغلاق نهائي", null, (_, _) => ExitForGood());
        var tray = new NotifyIcon { Icon = Icon ?? SystemIcons.Application, Text = "ALYMAN TOOL", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
        tray.BalloonTipClicked += (_, _) => ShowFromTray();
        return tray;
    }

    private void Kick() { _kick.Stop(); _kick.Start(); }

    /// <summary>Windows' own file picker, for «أضف أداة»: only the path is taken, nothing is copied or run.</summary>
    private string? PickExe()
    {
        using var d = new OpenFileDialog
        {
            Title = "اختار ملف الأداة (exe)",
            Filter = "برامج (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false,
            RestoreDirectory = true,
        };
        return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
    }

    private void OnUi(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); }
        catch (InvalidOperationException) { }      // the window is closing
    }

    /// <summary>Into the background: the window goes, the icon beside the clock stays, and USB is still watched.</summary>
    private void HideToTray(bool quiet = false)
    {
        Hide();
        // in the background ALYMAN never competes with the tool in front: below-normal priority until it is opened
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        _usbTimer.Interval = BackPoll;      // a plug is still seen at once (WM_DEVICECHANGE); the poll is only a safety net
        try { if (_web.CoreWebView2 is { } c) c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low; }
        catch (InvalidOperationException) { }
        if (!quiet && !_toldTray)
        {
            _toldTray = true;
            _tray.ShowBalloonTip(6000, "ALYMAN شغّال بالخلفية",
                "أي جوال بتوصله بيتعرّف لحاله وبيطلعلك إشعار. ما بيلمس أي جوال شغّالة عليه أداة تانية.\nليرجع: كبسة على الأيقونة جنب الساعة. للإغلاق: كبسة يمين ← إغلاق نهائي",
                ToolTipIcon.Info);
        }
        RestartIfIdleInBackground();
    }

    private void ShowFromTray()
    {
        if (IsDisposed) return;
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        _usbTimer.Interval = FrontPoll;
        try { if (_web.CoreWebView2 is { } c) c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; }
        catch (InvalidOperationException) { }
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    /// <summary>A new version is ready and nobody is looking: start it now, in the background again, when no job runs.</summary>
    private void RestartIfIdleInBackground()
    {
        if (Visible || _exiting || !_updates.Ready || _bridge.Busy) return;
        AppLog.Info("نسخة جديدة جاهزة والبرنامج بالخلفية: إعادة تشغيل هادية");
        Restart();
    }

    /// <summary>The tray menu's «إغلاق نهائي». A running job (a driver install) is asked about first.</summary>
    private void ExitForGood()
    {
        if (_bridge.Busy && MessageBox.Show("في مهمة شغّالة هلّق (تركيب تعريف أو إصلاح)، وإذا سكّرت بتوقف بنصها.\n\nأكيد بدك تسكّر ALYMAN؟", "ALYMAN",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != DialogResult.Yes)
            return;
        Quit();
    }

    private void Quit()
    {
        _exiting = true;
        Close();
    }

    private async Task ToggleStartupAsync(ToolStripMenuItem item)
    {
        if (AppUpdate.ExePath is not { } exe) return;
        bool want = !item.Checked;
        item.Enabled = false;
        string? why = await Task.Run(() => AutoStart.SetAsync(want, exe)).ConfigureAwait(true);
        item.Enabled = true;
        if (why is null)
        {
            item.Checked = want;
            AppLog.Info(want ? "صار يقلع مع ويندوز بالخلفية" : "ما عاد يقلع مع ويندوز");
        }
        else
        {
            AppLog.Warn("يقلع مع ويندوز: " + why);
            _tray.ShowBalloonTip(5000, "ALYMAN", want ? "ما قدرت خلّيه يقلع مع ويندوز" : "ما قدرت لغي الإقلاع مع ويندوز", ToolTipIcon.Warning);
        }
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
            ShowFromTray();
            AppLog.Info("انطلب فتح البرنامج مرة تانية، رجعت النافذة المفتوحة لقدّام");
            return;
        }
        if (m.Msg == NativeMethods.DeviceChange && !_exiting) Kick();
        base.WndProc(ref m);
    }

    private static class NativeMethods
    {
        public const int UseImmersiveDarkMode = 20, BorderColor = 34, CaptionColor = 35, TextColor = 36, DeviceChange = 0x0219;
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

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();
#pragma warning restore SYSLIB1054
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _usbTimer.Dispose(); _kick.Dispose(); _closing.Dispose(); _web.Dispose(); _bridge.Dispose(); _updates.Dispose();
            _tray.Visible = false; _tray.ContextMenuStrip?.Dispose(); _tray.Dispose();
        }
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
            Quit();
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
        if (!Visible) core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;     // started at logon, beside the clock
        _usbTimer.Start();
        _ = Task.Run(() => _updates.RunAsync(_closing.Token));
        try { _startupItem.Checked = await Task.Run(() => AutoStart.IsOnAsync(_closing.Token)).ConfigureAwait(true); }
        catch (OperationCanceledException) { }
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
        // hidden beside the clock it comes back hidden: nobody is interrupted by a window popping up
        // a new version waits in ALYMAN.exe.next: it is started and swaps itself in once this one has ended
        if (Updater.TakeStaged(exe) is { } next) Program.StartNext(exe, next, tray: !Visible);
        else
        {
            string args = SingleInstance.RestartArg + (Visible ? string.Empty : " " + Alyman.Core.Pc.StartupTask.TrayArg);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, Arguments = args })?.Dispose();
        }
        Quit();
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
        if (_usbBusy) { _kickAgain = true; return; }     // a change during a scan is scanned right after it
        _usbBusy = true;
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var list = await Task.Run(UsbScanner.Scan, _closing.Token).ConfigureAwait(true);
            long tScan = watch.ElapsedMilliseconds;
            var now = DateTime.UtcNow;
            var phones = list.Where(d => d.Phone is not null).ToList();
            _links.Observe(now, phones.Select(d => d.InstanceId));
            string json = System.Text.Json.JsonSerializer.Serialize(new { ev = "usb", data = list }, Bridge.Json);
            if (json == _lastUsb) return;
            _lastUsb = json;
            Post(json);

            var (links, swapped, notPhones) = await Task.Run(() =>
            {
                // while Windows is still installing the phone's drivers, its hub and driver properties are left alone:
                // reading them in the middle of an install only slows it down
                DeviceProps.WaitInstalls(TimeSpan.FromSeconds(10));
                UsbLinkReader.Keep(phones.Select(p => p.InstanceId));
                // a phone maker's keyboard, mouse, monitor hub or camera is no phone: when any part of a device is a
                // peripheral (or the device is a hub), none of its parts gets a cable verdict
                var notPhones = UsbLinkReader.NotPhones(phones.Select(p => p.InstanceId));
                var l = phones.Where(p => p.DriverOk && Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(p.InstanceId) is { } k && !notPhones.Contains(k)).Select(p =>
                {
                    string? key = Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(p.InstanceId);
                    var v = Alyman.Core.Devices.UsbLinkAdvice.Judge(UsbLinkReader.Read(p.InstanceId),
                        Alyman.Core.Devices.UsbLinkAdvice.ExpectsHighSpeed(p.Phone), key is null ? 0 : _links.Drops(key, now));
                    return new { p.InstanceId, v.Level, v.Chip, v.Advice };
                }).ToList();
                return (l, GuardStore.Observe(AppContext.BaseDirectory, list), notPhones);
            }, _closing.Token).ConfigureAwait(true);
            // who each phone is (model), read without unlocking it: the USB name, Samsung Download mode, or fastboot.
            // The phone itself is asked only while ALYMAN is in front (see PhoneIdentityReader.ReadAsync)
            bool probe = Visible && WindowState != FormWindowState.Minimized && NativeMethods.GetForegroundWindow() == Handle && !ToolLauncher.IsQuiet;
            long tLinks = watch.ElapsedMilliseconds;
            var idents = await Task.Run(() => PhoneIdentityReader.ReadAsync(AppContext.BaseDirectory, phones, probe, _closing.Token), _closing.Token).ConfigureAwait(true);
            long tIdent = watch.ElapsedMilliseconds;
            _needProbe = !probe && idents.Values.Any(i => i.Model.Length == 0);
            // «سجل الزبائن»: each phone's visit follows the scan (model, brand and modes only, nothing personal)
            var seen = phones.Where(p => p.Phone is { Brand: not "UsbDk" })
                .GroupBy(p => Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(p.InstanceId) ?? p.InstanceId, StringComparer.OrdinalIgnoreCase)
                .Where(g => !notPhones.Contains(g.Key))
                .Select(g => new Alyman.Core.Reports.SeenPhone(g.Key, g.First().Phone!.Brand, g.First().Phone!.Mode.Length > 0 ? g.First().Phone!.Mode : g.First().Phone!.Label,
                    g.Select(r => idents.GetValueOrDefault(r.InstanceId)?.Model).FirstOrDefault(m => !string.IsNullOrEmpty(m)) ?? string.Empty))
                .ToList();
            await Task.Run(() => JobBookStore.Change(AppContext.BaseDirectory, f => Alyman.Core.Reports.JobBook.Observe(f, DateTime.Now, seen)), _closing.Token).ConfigureAwait(true);
            Announce(phones, notPhones, idents);
            Post(System.Text.Json.JsonSerializer.Serialize(new
            {
                ev = "ident",
                data = idents.Select(kv => new { instanceId = kv.Key, kv.Value.Model, kv.Value.Extra, kv.Value.Source, kv.Value.Note }).ToList(),
            }, Bridge.Json));
            int failed = list.Count(d => Alyman.Core.Devices.UsbLinkAdvice.IsFailedLink(d.InstanceId));
            Post(System.Text.Json.JsonSerializer.Serialize(new { ev = "link", data = new { links, failed } }, Bridge.Json));
            Post(System.Text.Json.JsonSerializer.Serialize(new { ev = "guard", data = swapped.Select(Bridge.GuardJson).ToList() }, Bridge.Json));
            var linkMap = links.ToDictionary(x => x.InstanceId, x => (x.Level, x.Chip, x.Advice));
            var cards = await Task.Run(() => Cards(list, phones, notPhones, linkMap, swapped, idents), _closing.Token).ConfigureAwait(true);
            Post(System.Text.Json.JsonSerializer.Serialize(new { ev = "cards", data = cards }, Bridge.Json));
            // slow scans are written down with where the time went, so a help report shows it
            if (watch.ElapsedMilliseconds > 4000)
                AppLog.Warn("فحص USB بطيء: " + watch.ElapsedMilliseconds + " ms (القائمة " + tScan + "، الكابل والحارس " + (tLinks - tScan) + "، الموديل " + (tIdent - tLinks)
                            + "، الباقي " + (watch.ElapsedMilliseconds - tIdent) + ")");
        }
        catch (OperationCanceledException) { }
        catch (System.Management.ManagementException) { }
        catch (System.Runtime.InteropServices.COMException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("مراقبة USB: " + e.Message); }
        finally
        {
            _usbBusy = false;
            if (_kickAgain && !_exiting) { _kickAgain = false; Kick(); }
        }
    }

    /// <summary>
    /// One card per plugged phone (all its USB parts together): a light, one sentence and one button, from the fixed
    /// rules of <see cref="Alyman.Core.Devices.NextSteps"/>.
    /// </summary>
    private static List<object> Cards(IReadOnlyList<UsbDevice> all, List<UsbDevice> phones, HashSet<string> notPhones,
        Dictionary<string, (string Level, string Chip, string Advice)> links, IReadOnlyList<GuardRow> swapped, Dictionary<string, Alyman.Core.Phone.PhoneIdentity> idents)
    {
        var working = all.Where(d => d.DriverOk).Select(d => d.InstanceId).ToList();
        var cards = new List<object>();
        foreach (var g in phones.Where(p => p.Phone is { Brand: not "UsbDk" })
                     .GroupBy(p => Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(p.InstanceId) ?? p.InstanceId, StringComparer.OrdinalIgnoreCase))
        {
            if (notPhones.Contains(g.Key)) continue;
            var rows = g.ToList();
            var mode = rows[0].Phone!;
            string model = rows.Select(r => idents.GetValueOrDefault(r.InstanceId)?.Model).FirstOrDefault(m => !string.IsNullOrEmpty(m))
                           ?? rows.Select(r => r.Model).FirstOrDefault(m => m.Length > 0) ?? string.Empty;
            var parts = rows.Select(r => new Alyman.Core.Devices.PhonePart(r.InstanceId, r.Name, r.ErrorCode,
                r.ErrorCode != 0 && Alyman.Core.Pc.DeviceProblem.Triage(r.InstanceId, r.Name, [], working) is not null)).ToList();
            var link = rows.Select(r => links.TryGetValue(r.InstanceId, out var l) ? l : default).FirstOrDefault(l => l.Level is not null);
            var guard = swapped.FirstOrDefault(x => x.State == "replaced" && rows.Any(r => r.InstanceId.Equals(x.InstanceId, StringComparison.OrdinalIgnoreCase)));
            bool adb = rows.Any(r => r.DriverOk && r.Name.Contains("ADB", StringComparison.OrdinalIgnoreCase));
            var sit = new Alyman.Core.Devices.PhoneSituation(g.Key, model.Length > 0 ? model : mode.Label, mode, parts,
                link.Level ?? string.Empty, link.Chip ?? string.Empty, link.Advice ?? string.Empty, guard?.Entry.Key ?? string.Empty, adb);
            var step = Alyman.Core.Devices.NextSteps.Decide(sit);
            cards.Add(new
            {
                key = g.Key, title = sit.Title, mode = mode.Label, family = mode.Family.ToString(), model, level = step.Level.ToString(), step.Rule, step.Sentence, step.Action, step.Arg, step.Label, step.HelpTitle, step.Help,
                first = rows[0].InstanceId,
            });
        }
        return cards;
    }

    /// <summary>
    /// In the background, a phone that arrives (or switches mode) is told beside the clock: who it is and whether its
    /// driver works. A Windows notification only: it never takes the focus from the tool in front.
    /// </summary>
    private void Announce(List<UsbDevice> phones, HashSet<string> notPhones, Dictionary<string, Alyman.Core.Phone.PhoneIdentity> idents)
    {
        static string Whole(UsbDevice d) => Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(d.InstanceId) ?? d.InstanceId;
        var now = phones
            .Where(p => p.Phone is { Brand: not "UsbDk" } && !notPhones.Contains(Whole(p)))     // UsbDk: Chimera holding a phone, not a new one
            .GroupBy(p => Whole(p) + "|" + p.Phone!.Label, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var before = _seenPhones;
        _seenPhones = now.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (before is null || Visible) return;          // the first look at start is no arrival; in front the page shows it
        var fresh = now.Where(kv => !before.Contains(kv.Key)).Select(kv => kv.Value).ToList();
        if (fresh.Count == 0) return;
        var wholesBefore = before.Select(k => k[..k.LastIndexOf('|')]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool allOk = fresh.All(rows => rows.All(r => r.DriverOk));
        var lines = fresh.Take(3).Select(rows =>
        {
            string model = rows.Select(r => idents.GetValueOrDefault(r.InstanceId)?.Model).FirstOrDefault(m => !string.IsNullOrEmpty(m)) ?? string.Empty;
            string what = (model.Length > 0 ? model + " · " : string.Empty) + rows[0].Phone!.Label;
            return what + (rows.All(r => r.DriverOk) ? "  ✔ التعريف شغّال" : "  ✖ ناقصه تعريف");
        });
        string title = fresh.Count > 1 ? "انوصل " + fresh.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " أجهزة"
            : wholesBefore.Contains(Whole(fresh[0][0])) ? "الجوال بدّل وضعه" : "انوصل جوال";
        _tray.ShowBalloonTip(6000, title, string.Join("\n", lines) + (allOk ? string.Empty : "\nكبسة هون لتفتح ALYMAN"), allOk ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }
}
