using System.Reflection;
using Alyman.Core.Pc;
using Alyman.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Alyman.App;

/// <summary>
/// The window: a WebView2 that shows the embedded page at https://app.alyman/, and the icon beside the clock. The
/// page is only a view. All the work is done by <see cref="Engine"/> and <see cref="Bridge"/>, so when the window is
/// closed to the clock the page (a whole browser, six processes) is let go, and opened again when it is wanted.
/// </summary>
internal sealed class MainForm : Form
{
    private const string Origin = "https://app.alyman";
    private const string Csp = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'none'; base-uri 'none'; form-action 'none'";

    /// <summary>
    /// The page is drawn by the processor, not the graphics card. It is a still page of text and cards, so nothing is
    /// lost, and an old graphics driver (or its overlay planes) can no longer stall the whole desktop, mouse
    /// included, whenever the window repaints. Nothing is looked up on the network by the browser itself either.
    /// </summary>
    private const string BrowserArguments = "--disable-gpu --disable-background-networking --disable-features=CalculateNativeWinOcclusion";

    private readonly Bridge _bridge;
    private readonly Engine _engine;
    private readonly UpdateService _updates;
    private readonly ClaudeLink _link;
    private readonly WeeklyCopy? _weekly;
    private readonly PolicyWatch? _policy;
    private readonly CancellationTokenSource _closing = new();
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _startupItem;
    /// <summary>Runs only after the window was hidden: lets the page go once nothing needs it.</summary>
    private readonly System.Windows.Forms.Timer _letGo = new() { Interval = 60_000 };
    private StallWatch? _stalls;

    private const string Moment = "لحظة…";

    /// <summary>In the page's place for the second it takes to open; when it cannot open, it says so and a click tries again.</summary>
    private readonly Label _opens = new()
    {
        Text = Moment, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
        BackColor = Color.FromArgb(0x0E, 0x0F, 0x11), ForeColor = Color.FromArgb(0xE3, 0xBD, 0x55), Font = new Font("Segoe UI", 15F),
    };
    private WebView2? _web;
    private bool _opening, _begun;
    /// <summary>The page listens (its script ran to the end). Before that, events are not sent: it asks for the state itself.</summary>
    private volatile bool _pageReady;
    /// <summary>The window is on the screen. Read by the engine from its own thread.</summary>
    private volatile bool _onScreen;
    private volatile IntPtr _handle;
    private int _pageCrashes;
    private long _lastCrash;
    /// <summary>Done when the page that is being opened talks; fails when its browser dies before that.</summary>
    private TaskCompletionSource? _pageUp;
    private readonly PageFolder _pageFolder = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ALYMAN"));
    /// <summary>False until the window is wanted for the first time: a start beside the clock shows nothing, not even for a moment.</summary>
    private bool _mayShow;
    /// <summary>True only for a real exit (the tray menu, an update restart): closing the window otherwise hides it.</summary>
    private bool _exiting;
    private bool _toldTray;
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
        _mayShow = !startHidden;
        Text = "ALYMAN TOOL — اليمان للاتصالات";
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        MinimumSize = new Size(980, 640);
        Size = new Size(1240, 800);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(0x0E, 0x0F, 0x11);    // the page's dark background: no white flash before it loads
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Controls.Add(_opens);
        _opens.Click += (_, _) => _ = OpenPageAsync();      // does nothing while a page is there or on its way
        _updates = new UpdateService(s =>
        {
            SayUpdate(s);
            OnUi(RestartIfIdleInBackground);
        });
        _bridge = new Bridge(AppContext.BaseDirectory, PostEvent, () => OnUi(Restart), exe => OnUi(() => OpenCopy(exe)), _updates, () => (string?)Invoke(new Func<string?>(PickExe)));
        _tray = BuildTray(out _startupItem);
        _engine = new Engine(AppContext.BaseDirectory, new EngineHost(
            PostEvent, () => _onScreen, () => _onScreen && NativeMethods.GetForegroundWindow() == _handle,
            (title, text, ok) => OnUi(() => _tray.ShowBalloonTip(6000, title, text, ok ? ToolTipIcon.Info : ToolTipIcon.Warning)),
            _bridge.TryStart, () => _bridge.Busy, () => { _weekly?.Pass(); _policy?.Pass(); }));
        _weekly = new WeeklyCopy(AppContext.BaseDirectory, () => _bridge.Busy || ToolLauncher.IsQuiet || _engine.FlashMode,
            (title, text, ok) => OnUi(() => _tray.ShowBalloonTip(8000, title, text, ok ? ToolTipIcon.Info : ToolTipIcon.Warning)), PostEvent, () => OnUi(RestartIfIdleInBackground));
        _bridge.Weekly = _weekly;
        _policy = new PolicyWatch(AppContext.BaseDirectory, () => _bridge.Busy || ToolLauncher.IsQuiet || _engine.FlashMode,
            (title, text, ok) => OnUi(() => _tray.ShowBalloonTip(10000, title, text, ok ? ToolTipIcon.Info : ToolTipIcon.Warning)), PostEvent, () => _engine.Refresh());
        _bridge.Policy = _policy;
        _link = new ClaudeLink(AppContext.BaseDirectory, new LinkHost(AskOnScreenAsync, _bridge.RunAsync, () => _bridge.RunningTitle,
            () => OnUi(Restart), () => OnUi(RestartIfIdleInBackground), _updates));
        _bridge.Link = _link;
        _bridge.JobEnded += () =>
        {
            _policy?.Changed();                    // and it may have brought or removed drivers
            _engine.Refresh();                     // a repair changes what the phone's card says, not always the list itself
            OnUi(RestartIfIdleInBackground);       // an update that waited for the job
        };
        _bridge.AutoHealChanged += _engine.SetAutoHeal;
        _bridge.PageReady += () =>
        {
            _pageReady = true;
            Volatile.Read(ref _pageUp)?.TrySetResult();
            OnUi(() => _opens.Visible = false);
            if (_updates.Staged is { } waiting) SayUpdate(waiting);       // made ready while there was no page to say it
            _engine.Replay();        // at once what was last seen, then a fresh look with the cable check
            _engine.Refresh();
        };
        // quiet mode starts or ends: the page says so
        ToolLauncher.Changed += SendQuiet;
        ToolLauncher.Changed += RestartWhenQuietEnds;
        _letGo.Tick += (_, _) => LetPageGo();
        Activated += (_, _) => _engine.CameToFront();
        VisibleChanged += (_, _) => _onScreen = Visible && WindowState != FormWindowState.Minimized;
        Resize += (_, _) => _onScreen = Visible && WindowState != FormWindowState.Minimized;
        FormClosing += (_, e) =>
        {
            // the X (or Alt+F4) keeps ALYMAN running beside the clock; only the tray menu or an update really closes it
            if (!_exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideToTray(); return; }
            _exiting = true;
            _letGo.Stop();
            _link.Dispose();
            _closing.Cancel();
            _tray.Visible = false;
            AdbServer.StopIfIdle(wait: false);
        };
    }

    // ---------- the icon beside the clock ----------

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

    /// <summary>Into the background: the window goes, the icon beside the clock stays, and USB is still watched.</summary>
    private void HideToTray()
    {
        Hide();
        SetPriority(System.Diagnostics.ProcessPriorityClass.BelowNormal);
        _letGo.Start();
        if (!_toldTray)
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
        if (IsDisposed || _exiting) return;
        _letGo.Stop();
        SetPriority(System.Diagnostics.ProcessPriorityClass.Normal);
        _mayShow = true;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (_pageReady) _engine.Refresh();        // the cable check and the models that wait for an open window
        var closing = _closing.Token;
        _ = Task.Run(() => _updates.OpenedAsync(closing));
        _ = OpenPageAsync();
    }

    /// <summary>In the background ALYMAN never competes with the tool in front.</summary>
    private static void SetPriority(System.Diagnostics.ProcessPriorityClass p)
    {
        try { using var me = System.Diagnostics.Process.GetCurrentProcess(); me.PriorityClass = p; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// <summary>
    /// A new version is ready and nobody is looking: start it now, in the background again, when no job runs. Never while
    /// a tool ALYMAN opened is running: the new copy would not know of it, and quiet mode would end in the middle of a flash.
    /// </summary>
    private void RestartIfIdleInBackground()
    {
        if (Visible || _exiting || !_updates.Ready || _bridge.Busy || _link.Engaged || ToolLauncher.IsQuiet || _weekly?.Running == true) return;
        AppLog.Info("نسخة جديدة جاهزة والبرنامج بالخلفية: إعادة تشغيل هادية");
        Restart();
    }

    /// <summary>The page's line «تحديث جديد جاهز» with its restart button.</summary>
    private void SayUpdate(StagedUpdate s) => PostEvent(System.Text.Json.JsonSerializer.Serialize(new { ev = "update", data = s }, Bridge.Json));

    /// <summary>An update that waited for a flashing tool.</summary>
    private void RestartWhenQuietEnds() => OnUi(RestartIfIdleInBackground);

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

    // ---------- the window ----------

    /// <summary>A start beside the clock makes the window (it hears Windows' device signals) without ever showing it.</summary>
    protected override void SetVisibleCore(bool value)
    {
        if (value && !_mayShow)
        {
            if (!IsHandleCreated) CreateHandle();
            value = false;
        }
        base.SetVisibleCore(value);
    }

    /// <summary>
    /// The title bar in the sidebar's near-black with a quiet text and edge, so the window reads as one piece:
    /// Windows 11 takes the exact colours, Windows 10 (20H1 and later) its dark title bar. Older Windows ignore both.
    /// </summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _handle = Handle;
        // COLORREF is 0x00BBGGRR: caption #0A0B0D, text #A3A5AB, edge #26282D
        int dark = 1, caption = 0x000D0B0A, text = 0x00ABA5A3, edge = 0x002D2826;
        _ = NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.UseImmersiveDarkMode, ref dark, sizeof(int));
        _ = NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.CaptionColor, ref caption, sizeof(int));
        _ = NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.BorderColor, ref edge, sizeof(int));
        _ = NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.TextColor, ref text, sizeof(int));
        if (_begun) return;
        _begun = true;
        BeginInvoke(Begin);
    }

    /// <summary>Everything that runs without the page. The page itself is opened only when there is a window to show it in.</summary>
    private async void Begin()
    {
        _stalls = new StallWatch();
        _engine.Start();
        _ = Task.Run(() => _updates.RunAsync(_closing.Token));
        _ = Task.Run(_link.StartIfOn);
        // a new version on trial proves itself by its page, also when it starts beside the clock
        if (_mayShow || _confirmed == 0) _ = OpenPageAsync();
        else SetPriority(System.Diagnostics.ProcessPriorityClass.BelowNormal);
        if (!_mayShow) _letGo.Start();

        // adb and fastboot: fetched from Google by the program itself when missing, and kept up to date once a week
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), _closing.Token).ConfigureAwait(false);
                if (await PlatformToolsStore.EnsureAsync(AppContext.BaseDirectory, new AppLogJob("أدوات ADB: "), force: false, _closing.Token).ConfigureAwait(false))
                    PostEvent(System.Text.Json.JsonSerializer.Serialize(new { ev = "tools", data = new { ready = true } }, Bridge.Json));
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
        try { _startupItem.Checked = await Task.Run(() => AutoStart.IsOnAsync(_closing.Token)).ConfigureAwait(true); }
        catch (OperationCanceledException) { }
    }

    protected override void WndProc(ref Message m)
    {
        if (ShowMessage != 0 && m.Msg == ShowMessage)
        {
            ShowFromTray();
            AppLog.Info("انطلب فتح البرنامج مرة تانية، رجعت النافذة المفتوحة لقدّام");
            return;
        }
        // Windows says a device came, left or changed: noted in a moment, looked at on the engine's own thread
        if (m.Msg == NativeMethods.DeviceChange && !_exiting) _engine.Signal();
        base.WndProc(ref m);
    }

    /// <summary>Asks the copy that is already open to come to the front (see <see cref="WndProc"/>).</summary>
    internal static void WakeOpenCopy()
    {
        if (ShowMessage == 0) return;
        _ = NativeMethods.AllowSetForegroundWindow(NativeMethods.AsfwAny);    // let the open copy take the foreground
        _ = NativeMethods.PostMessage(NativeMethods.HwndBroadcast, ShowMessage, IntPtr.Zero, IntPtr.Zero);
    }

    private static readonly int ShowMessage = NativeMethods.RegisterWindowMessage("ALYMAN-TOOL-show-the-open-copy");

    /// <summary>
    /// Windows' own file picker, for a tool that is not on the desktop: only the path is taken, nothing is copied or run. Its
    /// "Desktop" is the user's own folder only, so the one for all users is given a place of its own beside it.
    /// </summary>
    private string? PickExe()
    {
        using var d = new OpenFileDialog
        {
            Title = "اختار ملف الأداة (exe)",
            Filter = "برامج واختصارات|*.exe;*.lnk",
            CheckFileExists = true,
            Multiselect = false,
            RestoreDirectory = true,
        };
        if (Directory.Exists(DesktopPrograms.Shared)) d.CustomPlaces.Add(DesktopPrograms.Shared);
        return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
    }

    /// <summary>«Claude بده يصلّح»: asked on this window's thread, also while the window itself is beside the clock.</summary>
    private Task<Alyman.Core.Link.Consent> AskOnScreenAsync(IReadOnlyList<Alyman.Core.Link.LinkFix> fixes)
    {
        var answer = new TaskCompletionSource<Alyman.Core.Link.Consent>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (IsDisposed || !IsHandleCreated || _exiting) return Task.FromResult(Alyman.Core.Link.Consent.NoAnswer);
        BeginInvoke(async () =>
        {
            try { answer.TrySetResult(await ApproveForm.AskAsync(fixes, Icon).ConfigureAwait(true)); }
#pragma warning disable CA1031 // a question that cannot be shown is not approved; the reason goes to the log
            catch (Exception e) { AppLog.Error("نافذة الموافقة", e); answer.TrySetResult(Alyman.Core.Link.Consent.NoAnswer); }
#pragma warning restore CA1031
        });
        return answer.Task;
    }

    private void OnUi(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); }
        catch (InvalidOperationException) { }      // the window is closing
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
            string args = SingleInstance.RestartArg + (Visible ? string.Empty : " " + StartupTask.TrayArg);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, Arguments = args })?.Dispose();
        }
        Quit();
    }

    /// <summary>Closes this window and opens another copy of the program: the one the kit has just put in its place.</summary>
    private void OpenCopy(string exe)
    {
        AppLog.Info("فتح النسخة يلي بمكانها: " + exe);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, Arguments = SingleInstance.RestartArg, WorkingDirectory = Path.GetDirectoryName(exe) })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) { AppLog.Error("ما انفتحت النسخة", e); return; }
        Quit();
    }

    // ---------- the page ----------

    /// <summary>Opens the page when there is none. Never throws: a page that cannot open is said in the log.</summary>
    private async Task OpenPageAsync()
    {
        if (_web is not null || _opening || _exiting) return;
        _opening = true;
        try { await MakePageAsync().ConfigureAwait(true); }
        catch (WebView2RuntimeNotFoundException)
        {
            AppLog.Error("WebView2 غير مثبّت");
            DropPage();
            if (!Visible) return;                 // beside the clock nothing pops up: asked when the window is opened
            // nothing to install by hand: the program fetches Microsoft's own installer, checks its signature and runs it
            if (await WebView2Setup.OfferAsync(this).ConfigureAwait(true) && AppUpdate.ExePath is not null) Restart();
            else Quit();
        }
#pragma warning disable CA1031 // the window must say what is wrong instead of staying black
        catch (Exception e)
        {
            DropPage();
            if (_exiting) return;
            AppLog.Error("ما انفتحت صفحة البرنامج", e);
            PageFailed(e switch
            {
                TimeoutException => "محرك الصفحة (WebView2) ما عم يرد",
                DllNotFoundException => "ملف WebView2Loader.dll ناقص: في برنامج حماية أو تنضيف عم يمسحه أو يمنعه",
                _ => e.Message,
            });
        }
#pragma warning restore CA1031
        finally { _opening = false; }
    }

    /// <summary>In the page's place: why there is none, and that a click tries again. The rest of the program works on.</summary>
    private void PageFailed(string why)
    {
        _opens.Text = "ما انفتحت واجهة البرنامج\n" + why + "\n\nاكبس هون لنجرّب مرة تانية\nإذا ما زبطت: أعد تشغيل الكمبيوتر، وابعت ملف السجل\n(التعريف التلقائي شغّال بالخلفية بدونها)";
        _opens.Cursor = Cursors.Hand;
        _opens.Visible = true;
        _opens.BringToFront();
    }

    /// <summary>How long each try may take until the page talks. It takes a second or two; an old PC that has just started, longer.</summary>
    private static readonly TimeSpan[] Patience = [TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(60)];

    /// <summary>
    /// Opens the page and sees it talk. Windows' browser can hang without a word (one left over from the last run holds its
    /// folder, or the folder is damaged after a power cut), so no step is waited for without a limit: what is left over is
    /// ended first, and after a try that failed a new folder is used.
    /// </summary>
    private async Task MakePageAsync()
    {
        _opens.Text = Moment;
        _opens.Cursor = Cursors.Default;
        _opens.Visible = true;
        _opens.BringToFront();
        for (int attempt = 0; ; attempt++)
        {
            string folder = _pageFolder.Current;
            int ended = await Task.Run(() => PageFolder.FreeAsync(folder, attempt == 0 ? TimeSpan.FromSeconds(3) : TimeSpan.Zero, _closing.Token)).ConfigureAwait(true);
            if (ended > 0) AppLog.Info("صفحة البرنامج: انسكّر متصفح عالق من تشغيل سابق (" + ended + " عملية)");
            if (_exiting) return;
            string step = string.Empty;
            try
            {
                await OpenOnceAsync(folder, Patience[attempt], s => step = s).ConfigureAwait(true);
                if (attempt > 0) AppLog.Info("صفحة البرنامج: انفتحت بالمحاولة " + (attempt + 1));
                _ = Task.Run(_pageFolder.DeleteOld);
                return;
            }
#pragma warning disable CA1031 // whatever it is, a fresh browser is tried before the window says that it cannot
            catch (Exception e) when (e is not (WebView2RuntimeNotFoundException or OperationCanceledException) && attempt < Patience.Length - 1 && !_exiting)
            {
                AppLog.Warn("صفحة البرنامج: المحاولة " + (attempt + 1) + " ما زبطت، وقفت عند «" + step + "»: " + e.GetType().Name + ": " + e.Message);
                DropPage();
                if (attempt == 0) AppLog.Info("صفحة البرنامج: مجلد جديد للمتصفح " + Path.GetFileName(_pageFolder.Renew()));
                _opens.Text = "الواجهة تأخرت، عم افتحها من جديد…";
                await Task.Delay(500, _closing.Token).ConfigureAwait(true);
            }
#pragma warning restore CA1031
        }
    }

    /// <summary>One try, up to the page's first word. Throws when it takes longer than <paramref name="patience"/> or its browser dies.</summary>
    private async Task OpenOnceAsync(string folder, TimeSpan patience, Action<string> step)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // a call into the browser that never answers is left behind; what becomes of it later interests nobody
        Task Within(Task t)
        {
            _ = t.ContinueWith(x => _ = x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var left = patience - clock.Elapsed;
            return t.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, _closing.Token);
        }

        var web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        _web = web;
        Controls.Add(web);
        _opens.BringToFront();
        _ = web.Handle;                // also in a window that was never shown (a trial beside the clock)
        step("تشغيل المتصفح");
        BrowserLoader.Ready();
        var making = CoreWebView2Environment.CreateAsync(null, folder, new CoreWebView2EnvironmentOptions(BrowserArguments));
        await Within(making).ConfigureAwait(true);
        step("وصل المتصفح بالنافذة");
        await Within(web.EnsureCoreWebView2Async(await making.ConfigureAwait(true))).ConfigureAwait(true);
        if (_exiting || !ReferenceEquals(_web, web)) return;
        step("تحميل الصفحة");
        var up = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _pageUp, up);
        Navigate(web);
        await Within(up.Task).ConfigureAwait(true);
    }

    private void Navigate(WebView2 web)
    {
        var core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = System.Diagnostics.Debugger.IsAttached;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = System.Diagnostics.Debugger.IsAttached;
        core.Settings.IsReputationCheckingRequired = false;      // only the page inside this exe is ever shown

        core.AddWebResourceRequestedFilter(Origin + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += ServeEmbedded;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.WebMessageReceived += OnMessage;
        core.ProcessFailed += (_, e) => OnPageFailed(web, e);
        core.Navigate(Origin + "/index.html");
    }

    /// <summary>A browser process died: the page is made anew instead of staying blank (a few times in a row, then a click asks for it).</summary>
    private void OnPageFailed(WebView2 web, CoreWebView2ProcessFailedEventArgs e)
    {
        AppLog.Warn("صفحة البرنامج: عملية وقفت (" + e.ProcessFailedKind + "، " + e.Reason + ")");
        if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return;
        // still opening: whoever opens it hears of it and tries again
        if (Volatile.Read(ref _pageUp)?.TrySetException(new InvalidOperationException("المتصفح وقف (" + e.ProcessFailedKind + ")")) == true) return;
        OnUi(() =>
        {
            if (!ReferenceEquals(web, _web)) return;      // said twice, or of a page that is gone already
            DropPage();
            if (Environment.TickCount64 - _lastCrash > 600_000) _pageCrashes = 0;
            _lastCrash = Environment.TickCount64;
            if (++_pageCrashes > 5) PageFailed("محرك الصفحة (WebView2) عم يوقف كل شوي");
            else if (Visible) _ = OpenPageAsync();
        });
    }

    /// <summary>Hidden for a while, no job running, and a trial proved: the browser is closed and its memory given back.</summary>
    private void LetPageGo()
    {
        if (Visible) { _letGo.Stop(); return; }
        if (_opening || _bridge.Busy || Volatile.Read(ref _confirmed) == 0 || OwnedForms.Length > 0) return;      // asked again in a minute
        _letGo.Stop();
        DropPage();
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        SetPriority(System.Diagnostics.ProcessPriorityClass.BelowNormal);
    }

    private void DropPage()
    {
        _pageReady = false;
        if (_web is not { } web) return;
        _web = null;
        Controls.Remove(web);
        web.Dispose();
    }

    /// <summary>Serves the page from resources inside the exe; nothing is read from disk.</summary>
    private void ServeEmbedded(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (sender is not CoreWebView2 core) return;
        var uri = new Uri(e.Request.Uri);
        string path = uri.AbsolutePath.TrimStart('/');
        if (path.Length == 0) path = "index.html";
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("wwwroot/" + path);
        var env = core.Environment;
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
        var from = _web;
        var token = _closing.Token;
        string reply = await Task.Run(() => _bridge.HandleAsync(json, token)).ConfigureAwait(true);
        if (ReferenceEquals(from, _web)) Post(reply);      // the page that asked is still the one that is open
    }

    /// <summary>An event for the page, from any thread. Without a page it is dropped: the next one asks for the state itself.</summary>
    private void PostEvent(string json)
    {
        if (_pageReady) OnUi(() => Post(json));
    }

    private void Post(string json)
    {
        if (IsDisposed || _web?.CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsJson(json); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }     // the browser just ended
    }

    private void SendQuiet() => PostEvent(System.Text.Json.JsonSerializer.Serialize(new { ev = "quiet", data = _bridge.ToolsJson() }, Bridge.Json));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ToolLauncher.Changed -= SendQuiet;
            ToolLauncher.Changed -= RestartWhenQuietEnds;
            _letGo.Dispose();
            _link.Dispose();
            _engine.Dispose();
            _weekly?.Dispose();
            _policy?.Dispose();
            _stalls?.Dispose();
            _web?.Dispose();
            _bridge.Dispose();
            _updates.Dispose();
            _closing.Dispose();
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
        }
        base.Dispose(disposing);
    }

    private static class NativeMethods
    {
        public const int UseImmersiveDarkMode = 20, BorderColor = 34, CaptionColor = 35, TextColor = 36, DeviceChange = 0x0219;
        public static readonly IntPtr HwndBroadcast = new(0xFFFF);
        public const int AsfwAny = -1;

#pragma warning disable SYSLIB1054 // one plain call; LibraryImport would need unsafe code for the whole project
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        public static extern int RegisterWindowMessage(string name);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool AllowSetForegroundWindow(int processId);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        public static extern IntPtr GetForegroundWindow();
#pragma warning restore SYSLIB1054
    }
}
