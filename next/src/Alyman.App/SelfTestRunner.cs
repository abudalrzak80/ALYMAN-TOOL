using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Alyman.Core.Pc;
using Alyman.Windows;
using Microsoft.Web.WebView2.Core;

using CheckState = Alyman.Core.Pc.CheckState;

namespace Alyman.App;

/// <summary>
/// The self-test on this PC (see <see cref="SelfTest"/>). Everything here only reads: no driver is touched, no
/// phone port is opened, adb is not started (only "adb version"), nothing is written except the report.
/// </summary>
internal static class SelfTestRunner
{
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static readonly string[] PageFiles = ["index.html", "app.js", "app.css"];

    public static async Task<SelfTestReport> RunAsync(string stationRoot, Action<SelfCheck>? each = null, CancellationToken ct = default)
    {
        var checks = new List<SelfCheck>();
        async Task Do(string key, string title, Func<CancellationToken, Task<(CheckState, string)>> work)
        {
            var c = await SelfTest.RunAsync(key, title, work, ct: ct).ConfigureAwait(false);
            checks.Add(c);
            each?.Invoke(c);
        }
        static Task<(CheckState, string)> R(CheckState s, string d) => Task.FromResult((s, d));

        await Do("app", "البرنامج", _ =>
        {
            bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            string d = "v" + AppUpdate.Current.ToString(3) + " · " + RuntimeInformation.OSDescription + " · " + (Environment.Is64BitProcess ? "64" : "32") + " بت · "
                       + (admin ? "شغّال كمسؤول" : "مو شغّال كمسؤول");
            return R(admin && Environment.Is64BitProcess ? CheckState.Ok : CheckState.Warn, d);
        }).ConfigureAwait(false);

        await Do("page", "صفحة البرنامج (جوّا الملف)", _ =>
        {
            var asm = Assembly.GetExecutingAssembly();
            var missing = PageFiles.Where(f =>
            {
                using var s = asm.GetManifestResourceStream("wwwroot/" + f);
                return s is null || s.Length == 0;
            }).ToList();
            return R(missing.Count == 0 ? CheckState.Ok : CheckState.Fail, missing.Count == 0 ? "كاملة" : "ناقص: " + string.Join("، ", missing));
        }).ConfigureAwait(false);

        await Do("webview2", "WebView2 (محرك الصفحة)", _ =>
        {
            try { BrowserLoader.Ready(); return R(CheckState.Ok, CoreWebView2Environment.GetAvailableBrowserVersionString()); }
            catch (WebView2RuntimeNotFoundException) { return R(CheckState.Warn, "مو منصّب: البرنامج بيعرض تنصيبه من مايكروسوفت أول ما ينفتح"); }
        }).ConfigureAwait(false);

        await Do("updates", "التحديث التلقائي", _ =>
            R(AppUpdate.IsReleaseBuild ? CheckState.Ok : CheckState.Warn, AppUpdate.IsReleaseBuild ? "مفعّل (موقّع بمفتاح اليمان)" : "مطفي: نسخة تطوير")).ConfigureAwait(false);

        bool? signed = null;
        await Do("signature", "التوقيع الرقمي لـ ALYMAN.exe", _ =>
        {
            if (AppUpdate.ExePath is not { } exe) return R(CheckState.Warn, "نسخة تطوير (ما في ملف exe)");
            signed = CatalogSignature.TrustedFile(exe);
            return R(signed == true ? CheckState.Ok : CheckState.Warn, signed == true ? "موقّع وويندوز بيثق فيه"
                : "مو موقّع بتوقيع Authenticode: Smart App Control و SmartScreen ممكن يمنعوه أو يحذّروا منه");
        }).ConfigureAwait(false);

        await Do("windows", "إعدادات ويندوز للتفليش", _ =>
        {
            var f = WindowsReadiness.Read();
            var rows = FlashReadiness.Evaluate(f, signed);
            // the edition by its own name, and each warning with its reason: a title alone does not say what to do
            var warns = rows.Where(r => r.Level == Readiness.Warn).Select(r => r.Title + " (" + r.Detail + ")").ToList();
            string edition = f.Edition.Length > 0 ? " · " + f.Edition : string.Empty;
            return R(warns.Count == 0 ? CheckState.Ok : CheckState.Warn, FlashReadiness.Name(f) + edition + (warns.Count == 0 ? " · ما في عوائق" : " · انتبه: " + string.Join("، ", warns)));
        }).ConfigureAwait(false);

        // dism, chkdsk and pnputil answer in the console code page: the repairs read them through this
        await Do("oem", "ترميز أوامر ويندوز", _ =>
        {
            var e = ProcessRunner.Oem;
            return R(CheckState.Ok, e.WebName + " (" + N(e.CodePage) + ")");
        }).ConfigureAwait(false);

        await Do("usb", "قراءة أجهزة USB", _ =>
        {
            // the look that runs by itself: its own time is written, and a slow one is worth knowing
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var list = UsbScanner.Scan();
            long ms = clock.ElapsedMilliseconds;
            int phones = list.Count(d => d.Phone is not null);
            return R(ms < 1000 ? CheckState.Ok : CheckState.Warn, N(list.Count) + " جهاز USB، منهم " + N(phones) + " جوال أو وضع جوال · القراءة " + N((int)ms) + " ms");
        }).ConfigureAwait(false);

        await Do("devices", "قائمة الأجهزة مقارنة مع ويندوز", _ =>
        {
            var (count, differences) = DeviceListCheck.Compare();
            return differences.Count == 0 && count > 0 ? R(CheckState.Ok, N(count) + " جهاز، متل مدير الأجهزة بالضبط")
                : R(count == 0 ? CheckState.Fail : CheckState.Warn, N(count) + " جهاز · فرق: " + string.Join(" ؛ ", differences));
        }).ConfigureAwait(false);

        await Do("problems", "مدير الأجهزة (العلامات الصفرا)", _ =>
        {
            var p = PcInfo.Problems();
            int real = p.Count(x => x.Minor is null);
            return R(real == 0 ? CheckState.Ok : CheckState.Warn, N(real) + " عطل حقيقي · " + N(p.Count - real) + " تنبيه خفيف");
        }).ConfigureAwait(false);

        await Do("defender", "Defender", _ =>
        {
            var st = DefenderReader.Status();
            if (!st.Available) return R(CheckState.Warn, "ما انقرأ (ممكن في برنامج حماية تاني)");
            var infected = DefenderReader.ActiveInfections();
            string d = (st.RealTimeOn ? "الحماية الفورية شغّالة" : "الحماية الفورية مطفية") + " · " + N(SecurityReview.Summaries(DefenderReader.Detections()).Count) + " إنذار بآخر "
                       + N(DefenderReader.Days) + " يوم · " + (infected.Count == 0 ? "ما في إصابة نشطة" : N(infected.Count) + " إصابة نشطة");
            return R(st.RealTimeOn && infected.Count == 0 ? CheckState.Ok : CheckState.Warn, d);
        }).ConfigureAwait(false);

        await Do("modes", "تعاريف أوضاع الجوال (جاهزة مسبقاً)", _ =>
        {
            var s = ModeDriverStore.Status();
            int ready = s.Count(m => m.Ready);
            var missing = s.Where(m => !m.Ready).Select(m => m.PackName + " " + m.Label).Take(6).ToList();
            return R(ready == s.Count ? CheckState.Ok : CheckState.Warn, N(ready) + " من " + N(s.Count) + " جاهزة"
                + (missing.Count == 0 ? string.Empty : " · الناقص: " + string.Join("، ", missing) + " (من «تعاريف الجوال» ← جهّز كل الأوضاع)"));
        }).ConfigureAwait(false);

        await Do("policy", "سياسة ويندوز للتعاريف القديمة", async t =>
        {
            var r = await DriverPolicyStore.ReportAsync(stationRoot, t).ConfigureAwait(false);
            int risk = r.Drivers.Count(d => d.Risk), without = r.Drivers.Count(d => d.Risk && (d.Replacement.Length == 0 || d.Missing.Count > 0));
            string own = DriverPolicyStore.EvaluationValues();
            return (risk > 0 && r.Look.Mode == Alyman.Core.Drivers.PolicyMode.Enforced ? CheckState.Warn : CheckState.Ok,
                r.Look.Mode + " · " + N(r.Drivers.Count) + " تعريف: " + N(r.Drivers.Count(d => d.Fate == Alyman.Core.Drivers.DriverFate.Listed)) + " قديم مسموح، " + N(risk) + " بيوقف (" + N(without) + " بلا بديل)"
                + " · اللائحة " + r.Look.List.Version + (r.Look.List.OfThisWindows ? " من هالويندوز" : " من البرنامج") + " · سجل ويندوز " + N(r.Memory.Seen.Count) + (own.Length > 0 ? " · " + own : string.Empty));
        }).ConfigureAwait(false);

        await Do("guard", "حارس التعاريف", _ =>
        {
            var rows = GuardStore.Rows(stationRoot);
            return R(CheckState.Ok, N(rows.Count) + " تعريف محفوظ");
        }).ConfigureAwait(false);

        await Do("backup", "نسخة المحل الأسبوعية", _ =>
        {
            var s = ShopBackupStore.State(stationRoot);
            return R(s.Level == BackupLevel.Good ? CheckState.Ok : CheckState.Warn, s.Title + ": " + s.Words);
        }).ConfigureAwait(false);

        await Do("shoptools", "أدواتي (أدوات التفليش المسجّلة)", _ =>
        {
            var list = ShopToolStore.Read(stationRoot).Tools;
            var gone = list.Where(t => !File.Exists(t.Path)).Select(t => t.Name).ToList();
            return R(gone.Count == 0 ? CheckState.Ok : CheckState.Warn, N(list.Count) + " أداة" + (gone.Count == 0 ? string.Empty : " · ملفها مش موجود: " + string.Join("، ", gone)));
        }).ConfigureAwait(false);

        await Do("adb", "أدوات ADB و Fastboot", async t =>
        {
            var a = await AdbClient.LocateAsync(stationRoot, t).ConfigureAwait(false);
            return a.AdbPath is null ? (CheckState.Warn, "مو موجودة: البرنامج بينزّلها من Google لحاله")
                : (CheckState.Ok, "موجودة" + (a.FastbootPath is null ? " (بدون fastboot)" : string.Empty));
        }).ConfigureAwait(false);

        await Do("autostart", "الإقلاع مع ويندوز", async t =>
            (CheckState.Ok, await AutoStart.IsOnAsync(t).ConfigureAwait(false) ? "مفعّل" : "مطفي (من أيقونة الساعة ← يقلع مع ويندوز)")).ConfigureAwait(false);

        // written by StallWatch while the program runs: whether the PC hangs, and whether ALYMAN had a part in it
        await Do("stalls", "تعليق الكمبيوتر (آخر 7 أيام)", _ =>
        {
            string dir = AppLog.Folder ?? Path.Combine(stationRoot, "logs");
            var lines = new List<string>();
            var since = DateTime.Now.AddDays(-7);
            if (Directory.Exists(dir))
                foreach (string f in Directory.EnumerateFiles(dir, "alyman-*.log").Where(f => File.GetLastWriteTime(f) >= since))
                {
                    // shared: today's file is being written
                    using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var r = new StreamReader(s);
                    while (r.ReadLine() is { } line) lines.Add(line);
                }
            var (count, worst, working) = StallMeter.Count(lines);
            return count == 0 ? R(CheckState.Ok, "ما انكتب ولا مرة")
                : R(CheckState.Warn, N(count) + " مرة مكتوبة بالسجل · أطولها " + N((int)Math.Min(worst, int.MaxValue)) + " ms · منها " + N(working) + " واليمان عم يشتغل");
        }).ConfigureAwait(false);

        await Do("logs", "مجلد السجلات", _ =>
        {
            foreach (var dir in new[] { AppLog.Folder, Path.Combine(stationRoot, "logs"),
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ALYMAN", "logs") })
            {
                if (string.IsNullOrEmpty(dir)) continue;
                try
                {
                    Directory.CreateDirectory(dir);
                    string probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                    return R(CheckState.Ok, "بينكتب فيه: " + Alyman.Core.Reports.ReportScrub.Clean(dir));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return R(CheckState.Warn, "ما في مجلد بينكتب فيه السجل");
        }).ConfigureAwait(false);

        return new SelfTestReport(AppUpdate.Current.ToString(3), DateTime.Now, checks);
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>
    /// ALYMAN.exe --selftest [report.json]: no window; writes the report (JSON, and the same as text beside it) and
    /// returns the exit code. Without a path the report goes to the logs folder.
    /// </summary>
    public static int RunFromCommandLine(string[] args)
    {
        string station = AppContext.BaseDirectory;
        string path = args.Length > 1 && args[1].Length > 0 ? Path.GetFullPath(args[1])
            : Path.Combine(station, "logs", "selftest-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json");
        SelfTestReport report;
        try { report = RunAsync(station).GetAwaiter().GetResult(); }
#pragma warning disable CA1031 // a broken self-test is itself a failure to report, never a crash without a word
        catch (Exception e) { report = new SelfTestReport(AppUpdate.Current.ToString(3), DateTime.Now, [new SelfCheck("selftest", "الفحص الذاتي", CheckState.Fail, e.ToString(), 0)]); }
#pragma warning restore CA1031
        int code = SelfTest.ExitCode(report);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new { report.Version, report.At, updates = AppUpdate.IsReleaseBuild ? "on" : "off", exitCode = code, report.Checks }, Json), new UTF8Encoding(false));
            File.WriteAllText(Path.ChangeExtension(path, ".txt"), SelfTest.Text(report), new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 2; }
        return code;
    }
}
