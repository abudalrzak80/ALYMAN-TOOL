using Alyman.Core;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>
/// The one window on a customer's PC, when the program is started from the network stick: no page (such a PC has no
/// WebView2 and no internet to get it), nothing kept on the PC, no start at logon. Its one golden button gives the network
/// cards the stick's drivers and, as soon as the internet is there, the rest of the PC its own, without another click.
/// </summary>
internal sealed class NetStickForm : Form
{
    public const string Caption = "ALYMAN - تعاريف الشبكة";

    private static readonly Color Back = Color.FromArgb(0x0E, 0x0F, 0x11), Card = Color.FromArgb(0x16, 0x17, 0x1A), Gold = Color.FromArgb(0xE3, 0xBD, 0x55),
        Ink = Color.FromArgb(0xEC, 0xED, 0xEE), Muted = Color.FromArgb(0x9A, 0x9C, 0xA3), Good = Color.FromArgb(0x5F, 0xD0, 0x8A), Warn = Color.FromArgb(0xF0, 0xB4, 0x5A), Bad = Color.FromArgb(0xF0, 0x6A, 0x6A);

    private readonly string _stick;
    private readonly StickManifest? _made;
    private readonly Func<IReadOnlyList<PcPart>> _parts;
    private readonly Func<CancellationToken, Task<bool>> _ask;
    private readonly CancellationTokenSource _stop = new();
    private readonly Label _headline = Say(string.Empty, Ink, 12.5F);
    private readonly Label _net = Say(string.Empty, Muted, 9.5F);
    private readonly TableLayoutPanel _cards = new() { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, BackColor = Back, Margin = new Padding(0, 6, 0, 6) };
    private readonly RichTextBox _log = new() { ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Card, ForeColor = Ink, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9.5F), DetectUrls = false, TabStop = false, RightToLeft = RightToLeft.Yes };
    private readonly Button _all = Button("عرّف كل شي", Gold, Back), _wifi = Button("افتح شبكات الواي فاي", Card, Ink), _again = Button("افحص من جديد", Card, Ink);
    private readonly System.Windows.Forms.Timer _watch = new() { Interval = 5000 };

    private IReadOnlyList<StickDriver>? _drivers;
    private StickView _view = new([], [], [], []);
    private readonly HashSet<string> _noted = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy, _online, _restart, _asking, _counted, _tipped, _goOn, _done;

    /// <param name="parts">This PC's parts, and whether it is online: given only by a test that shows the window for other PCs.</param>
    public NetStickForm(string stick, Func<IReadOnlyList<PcPart>>? parts = null, Func<CancellationToken, Task<bool>>? online = null)
    {
        _stick = stick;
        _parts = parts ?? PcCatalog.ReadParts;
        _ask = online ?? NetStickDoctor.OnlineAsync;
        _made = NetStickStore.ReadManifest(stick);
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Caption;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 600);
        MinimumSize = new Size(640, 500);
        BackColor = Back;
        ForeColor = Ink;
        Font = new Font("Segoe UI", 11F);
        Padding = new Padding(20, 16, 20, 14);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Back };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) root.RowStyles.Add(i == 4 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        var title = Say("تعاريف الشبكة والواي فاي", Gold, 17F);
        title.Font = new Font("Segoe UI", 17F, FontStyle.Bold);
        var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, BackColor = Back, Margin = new Padding(0, 4, 0, 10) };
        buttons.Controls.AddRange([_all, _wifi, _again]);
        root.Controls.Add(title, 0, 0);
        root.Controls.Add(_headline, 0, 1);
        root.Controls.Add(_cards, 0, 2);
        root.Controls.Add(buttons, 0, 3);
        root.Controls.Add(_log, 0, 4);
        root.Controls.Add(_net, 0, 5);
        Controls.Add(root);
        ResumeLayout(performLayout: true);

        _all.Click += async (_, _) => await AllAsync();
        _again.Click += async (_, _) => await LookAsync();
        _wifi.Click += (_, _) => Wifi();
        _watch.Tick += async (_, _) => await WatchAsync();
        Shown += async (_, _) => { await LookAsync(); _watch.Start(); };
        FormClosing += (_, e) =>
        {
            if (_busy && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;                    // a driver is going in: never cut off half way
                Line(LogKind.Note, "استنّى لحظة لتخلص الشغلة، بعدين سكّر");
            }
            else _stop.Cancel();
        };
    }

    private static Label Say(string text, Color colour, float size) => new()
    { Text = text, ForeColor = colour, Font = new Font("Segoe UI", size), AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 6), UseMnemonic = false };

    private static Button Button(string text, Color back, Color fore)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, MinimumSize = new Size(120, 40), FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = fore,
            Margin = new Padding(0, 0, 10, 6), Padding = new Padding(12, 2, 12, 2), UseMnemonic = false, Visible = false,
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(0x2C, 0x2E, 0x33);
        b.FlatAppearance.BorderSize = back == Gold ? 0 : 1;
        return b;
    }

    /// <summary>Latin text (a maker's name, an ID) kept in its own direction inside an Arabic line.</summary>
    private static string Ltr(string s) => "\u200E" + s + "\u200E";

    private void Line(LogKind kind, string text)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(() => Line(kind, text)); } catch (InvalidOperationException) { } return; }
        _log.SelectionStart = _log.TextLength;
        _log.SelectionColor = kind switch { LogKind.Ok => Good, LogKind.Warn => Warn, LogKind.Bad => Bad, LogKind.Head => Gold, LogKind.Progress or LogKind.Info => Muted, _ => Ink };
        _log.AppendText((_log.TextLength > 0 ? "\n" : string.Empty) + text);
        _log.ScrollToCaret();
    }

    /// <summary>The window's log, and the file on the stick for later.</summary>
    private sealed class Log(NetStickForm form) : IJobLog
    {
        private readonly AppLogJob _file = new("فلاشة: ");
        public void Write(LogKind kind, string text) { form.Line(kind, text); _file.Write(kind, text); }
    }

    /// <summary>The first look is over and nothing runs.</summary>
    internal bool Idle => !_busy && _drivers is not null;

    private void Busy(bool on, string? headline = null)
    {
        _busy = on;
        foreach (var b in new[] { _all, _wifi, _again }) b.Enabled = !on;
        UseWaitCursor = on;
        if (headline is not null) _headline.Text = headline;
    }

    /// <summary>Runs one job of the window; whatever goes wrong ends in the log, never in a closed window.</summary>
    private async Task RunAsync(string headline, Func<IJobLog, Task> work)
    {
        if (_busy) return;
        Busy(true, headline);
        var log = new Log(this);
        try { await work(log); }
        catch (OperationCanceledException) { }
#pragma warning disable CA1031 // a failed job is told in the window; it must not close it
        catch (Exception e) { AppLog.Error("فلاشة الشبكة", e); log.Write(LogKind.Bad, "صار خطأ: " + e.Message); }
#pragma warning restore CA1031
        if (IsDisposed) return;
        Busy(false);
        Draw();
    }

    private async Task ReadAsync(IJobLog log)
    {
        (_drivers, _view) = await Task.Run(() =>
        {
            var d = _drivers ?? NetStickDoctor.ReadDrivers(_stick, Environment.OSVersion.Version.Build);
            return (d, NetStickDoctor.Look(_parts(), d));
        });
        if (!_counted) { _counted = true; log.Write(LogKind.Info, "عالفلاشة " + _drivers!.Select(d => d.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString(System.Globalization.CultureInfo.InvariantCulture) + " حزمة تعاريف شبكة لهالويندوز"); }
        _online = await _ask(_stop.Token);
        AppLog.Info("فلاشة: " + NetStickDoctor.Describe(_view) + (_online ? " · إنترنت" : " · بلا إنترنت"));
        // a card the stick has nothing for goes on its list at once, before anybody forgets it
        foreach (var c in _view.Missing.Where(c => c.Drivers.Count == 0)) Note(c, log);
    }

    private void Note(StickCard c, IJobLog log)
    {
        if (!_noted.Add(c.Part.InstanceId)) return;
        string id = NetStick.CardIds(c.Part.Ids) is { Count: > 0 } ids ? ids[0] : c.Part.Ids[0];
        log.Write(LogKind.Warn, (c.Drivers.Count > 0 ? "تعاريف الفلاشة ما مشيت على " : "ما في تعريف عالفلاشة لـ ") + Ltr(id));
        if (NetStickDoctor.Remember(_stick, c)) log.Write(LogKind.Note, "انحفظ عالفلاشة: جدّدها من كمبيوتر المحل وبيجيب تعريفه");
        else log.Write(LogKind.Note, "ما قدرت اكتب عالفلاشة (عليها حماية كتابة؟): صوّر هالمعرّف بجوالك");
        if (_tipped || _online) return;
        _tipped = true;
        log.Write(LogKind.Note, "وللعجلة: وصّل جوال أندرويد بالكبل وشغّل «ربط USB»: بيعطي إنترنت بلا تعريف");
    }

    private Task LookAsync() => RunAsync("عم دوّر على كروت الشبكة…", async log =>
    {
        bool first = _drivers is null;
        await ReadAsync(log);
        if (first)
        {
            // with a wrong clock every safe site refuses to open, and it looks like "no internet"
            if (_made is { } m && DateTime.Now < m.Made.AddDays(-1)) log.Write(LogKind.Warn, "⚠ ساعة الكمبيوتر غلط (" + Ltr(DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) + "): صلّح التاريخ، وإلا المواقع والتحديثات ما بتفتح");
        }
        foreach (var cd in _view.Cds) log.Write(LogKind.Note, "وصلة الواي فاي " + Ltr(NetStick.MakerOf(cd.Ids)) + " لسّا طالعة كقرص CD: افتح «هذا الكمبيوتر»، كبسة يمين على هالقرص ← Eject، بعدين «افحص من جديد»");
    });

    /// <summary>The golden button: the network's drivers from the stick, then all the others from the internet, now or the moment it is there.</summary>
    private Task AllAsync() => RunAsync("عم عرّف كل شي…", async log =>
    {
        foreach (var card in _view.Missing.Where(c => c.Drivers.Count > 0).ToList())
        {
            var (ok, restart) = await Task.Run(() => NetStickDoctor.FixAsync(card, log, _stop.Token));
            _restart |= restart;
            if (!ok) Note(card, log);
        }
        await ReadAsync(log);
        // a card that just got its driver needs some seconds to find a cable's or a known network
        for (int i = 0; i < 5 && !_online && _view.Working.Count > 0; i++) { await Task.Delay(TimeSpan.FromSeconds(2), _stop.Token); _online = await _ask(_stop.Token); }
        _goOn = !_online;
        if (_online)
        {
            var r = await Task.Run(() => NetStickDoctor.RestAsync(log, _stop.Token));
            _restart |= r.RestartNeeded;
            _done = r.Ok;
            await ReadAsync(log);
        }
        else if (_view.Working.Any(p => NetStick.IsWireless(p) != false))
        {
            log.Write(LogKind.Note, "اشبك عالواي فاي: أول ما يجي الإنترنت بكمّل باقي التعاريف لحالي");
            Wifi();
        }
        if (_restart) log.Write(LogKind.Note, "أعد تشغيل الكمبيوتر ليكمّل التعريف");
    });

    private void Wifi()
    {
        if (!NetStickDoctor.OpenWifi()) Line(LogKind.Note, "افتح الشبكات من أيقونة الشبكة جنب الساعة");
    }

    private async Task WatchAsync()
    {
        if (_busy || _asking) return;
        _asking = true;
        try
        {
            bool now = await _ask(_stop.Token);
            if (_busy || now == _online || IsDisposed) return;
            _online = now;
            Draw();
            if (now && _goOn) await AllAsync();
        }
        catch (OperationCanceledException) { }
        finally { _asking = false; }
    }

    private void Draw()
    {
        int ready = _view.Missing.Count(c => c.Drivers.Count > 0), lost = _view.Missing.Count - ready;
        _headline.Text = _restart ? "أعد تشغيل الكمبيوتر ليكمّل التعريف" : NetStick.Headline(ready, lost, _view.Working.Count, _view.Off.Count, _online, _done);
        _cards.SuspendLayout();
        while (_cards.Controls.Count > 0) _cards.Controls[0].Dispose();
        foreach (var c in _view.Missing) Row(Called(c.Part, c.Wireless), c.Drivers.Count > 0 ? "بلا تعريف · تعريفه عالفلاشة" : "بلا تعريف · مو عالفلاشة", c.Drivers.Count > 0 ? Warn : Bad);
        foreach (var p in _view.Working) Row(Called(p, NetStick.IsWireless(p)), "شغّال", Good);
        foreach (var p in _view.Off) Row(Called(p, NetStick.IsWireless(p)), "مطفي", Muted);
        _cards.ResumeLayout(performLayout: true);
        _all.Visible = ready > 0 || _online || _view.Working.Count > 0;
        _wifi.Visible = !_online && _view.Working.Any(p => NetStick.IsWireless(p) != false);
        _again.Visible = true;
        _net.ForeColor = _online ? Good : Muted;
        _net.Text = (_online ? "● الإنترنت شغّال" : "○ ما في إنترنت") + "   ·   اليمان للاتصالات" + (_made is { } m ? "   ·   فلاشة " + Ltr(m.Made.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) : string.Empty);
    }

    private static string Called(PcPart p, bool? wireless)
    {
        string maker = NetStick.MakerOf(p.Ids);
        string kind = wireless switch { true => "واي فاي", false => "شبكة سلكية", _ => "شبكة" };
        // without a driver Windows only says "Network Controller": who made it says more
        return p.Code == 0 && p.Name.Length > 0 ? Ltr(p.Name) : kind + (maker.Length > 0 ? "  ·  " + Ltr(maker) : string.Empty);
    }

    private void Row(string name, string state, Color colour)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, BackColor = Card, Margin = new Padding(0, 0, 0, 4), Padding = new Padding(12, 8, 12, 4) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(Say(name, Ink, 11F), 0, 0);
        row.Controls.Add(Say(state, colour, 10.5F), 1, 0);
        _cards.Controls.Add(row);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _watch.Dispose(); _stop.Dispose(); }
        base.Dispose(disposing);
    }
}
