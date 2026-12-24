using Alyman.Core.Link;

namespace Alyman.App;

/// <summary>
/// «Claude بده يصلّح»: the one click every repair through the link needs. ALYMAN shows it itself, so no program without
/// administrator rights (Claude included) can press it. It comes in front without taking the keyboard, a key pressed
/// for another window can never approve it, and nobody answering means no.
/// </summary>
internal sealed class ApproveForm : Form
{
    public const string Caption = "ALYMAN — Claude بده يصلّح";
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(3);

    private readonly TaskCompletionSource<Consent> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly System.Windows.Forms.Timer _late = new() { Interval = (int)Patience.TotalMilliseconds };
    private readonly System.Windows.Forms.Timer _ready = new() { Interval = 900 };
    private Consent _consent = Consent.No;

    /// <summary>Shows the question; call on the window's thread.</summary>
    public static Task<Consent> AskAsync(IReadOnlyList<LinkFix> fixes, Icon? icon)
    {
        var f = new ApproveForm(fixes, icon);
        f.Show();
        System.Media.SystemSounds.Asterisk.Play();
        return f._answer.Task;
    }

    private ApproveForm(IReadOnlyList<LinkFix> fixes, Icon? icon)
    {
        var back = Color.FromArgb(0x12, 0x16, 0x1F);
        var gold = Color.FromArgb(0xE0, 0xB9, 0x4A);
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Caption;
        if (icon is not null) Icon = icon;
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        BackColor = back;
        ForeColor = Color.FromArgb(0xF4, 0xEF, 0xE2);
        Font = new Font("Segoe UI", 11F);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(20, 16, 20, 16);

        const int width = 460;
        Label Say(string text, Color colour, Font? font = null) => new()
        {
            Text = text, ForeColor = colour, Font = font ?? Font, AutoSize = true, MaximumSize = new Size(width, 0), MinimumSize = new Size(width, 0),
            Margin = new Padding(0, 0, 0, 8), UseMnemonic = false,
        };
        var rows = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, BackColor = back };
        rows.Controls.Add(Say("Claude بده يعمل هالإصلاحات على هالكمبيوتر:", gold, new Font("Segoe UI", 13F, FontStyle.Bold)));
        foreach (var x in fixes)
        {
            rows.Controls.Add(Say("•  " + x.Title, ForeColor));
            if (x.Warning.Length > 0) rows.Controls.Add(Say("     " + x.Warning, Color.FromArgb(0xF0, 0xB4, 0x5A), new Font("Segoe UI", 9.5F)));
            if (x.Restart) rows.Controls.Add(Say("     بعدها بده إعادة تشغيل الكمبيوتر", Color.FromArgb(0xF0, 0xB4, 0x5A), new Font("Segoe UI", 9.5F)));
        }
        rows.Controls.Add(Say("وافق بس إذا إنت طلبت من Claude يصلّح. إذا ما كبست شي، ما بينعمل شي.", Color.FromArgb(0x9A, 0xA3, 0xB2), new Font("Segoe UI", 9.5F)));

        var yes = Button("موافق، صلّح", gold, Color.FromArgb(0x12, 0x16, 0x1F));
        var no = Button("لا", Color.FromArgb(0x2A, 0x31, 0x40), ForeColor);
        yes.Enabled = false;           // a click meant for what was under it does not count
        yes.TabIndex = 1;
        no.TabIndex = 0;
        yes.Click += (_, _) => End(Consent.Yes);
        no.Click += (_, _) => End(Consent.No);
        var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 8, 0, 0), BackColor = back };
        buttons.Controls.Add(yes);
        buttons.Controls.Add(no);
        rows.Controls.Add(buttons);
        Controls.Add(rows);
        CancelButton = no;
        ActiveControl = no;
        ResumeLayout(performLayout: true);

        _ready.Tick += (_, _) => { _ready.Stop(); yes.Enabled = true; };
        _late.Tick += (_, _) => End(Consent.NoAnswer);
        Shown += (_, _) => { _ready.Start(); _late.Start(); };
        FormClosed += (_, _) => _answer.TrySetResult(_consent);
    }

    private static Button Button(string text, Color back, Color fore)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, MinimumSize = new Size(120, 38), FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = fore,
            Margin = new Padding(0, 0, 10, 0), Padding = new Padding(10, 2, 10, 2), UseMnemonic = false,
        };
        b.FlatAppearance.BorderSize = 0;
        return b;
    }

    /// <summary>In front, but the keyboard stays with the window the technician is typing in.</summary>
    protected override bool ShowWithoutActivation => true;

    private void End(Consent c)
    {
        _consent = c;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _late.Dispose(); _ready.Dispose(); }
        _answer.TrySetResult(Consent.NoAnswer);
        base.Dispose(disposing);
    }
}
