using System.Diagnostics;
using System.Globalization;
using System.Security;
using Alyman.Core;
using Alyman.Core.Pc;
using Alyman.Core.Programs;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>How the shop's programs stand on this PC.</summary>
/// <param name="Others">What it had before and ALYMAN cannot fetch.</param>
/// <param name="Gone">Tools of the technician's own list whose program is not at its place.</param>
public sealed record ProgramLook(IReadOnlyList<ProgramRow> Rows, IReadOnlyList<ByHand> Others, IReadOnlyList<ShopTool> Gone)
{
    /// <summary>What the shop had and the button can bring back.</summary>
    public int Lost => Rows.Count(r => r.Had);
}

/// <summary>
/// «برامج المحل»: which programs a phone shop needs are missing, and their installation from the makers' own sites, one
/// after the other, without a window. ALYMAN does it itself and not through winget: a Windows LTSC has no winget, and on
/// a fresh Windows it often does not work yet.
/// </summary>
public static class ProgramStore
{
    private static readonly ShopFile<ProgramMemory> Kept = new("قائمة برامج المحل", s => Path.Combine(s, "Tools", ProgramMemory.FileName), ProgramMemory.IsGood, ProgramMemory.Parse, ProgramMemory.Serialize);

    private static readonly TimeSpan SetupLimit = TimeSpan.FromMinutes(25), FeatureLimit = TimeSpan.FromMinutes(45), ListWait = TimeSpan.FromSeconds(90), BusyWait = TimeSpan.FromSeconds(20), StillThere = TimeSpan.FromMinutes(2), OpenLook = TimeSpan.FromSeconds(3);
    private const int BusyTries = 9;
    private const long LeastFree = 1536L << 20;
    /// <summary>From this Windows on .NET Framework 3.5 is no part of Windows any more, but a program to download.</summary>
    private const int NoNetFx3 = 28000;
    private static readonly Uri NetFx3Setup = new("https://go.microsoft.com/fwlink/?LinkID=2337635");

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    // ---------- what is here ----------

    /// <summary>.NET Framework 3.5 is switched on.</summary>
    public static bool NetFx3()
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = root.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v3.5");
            return k?.GetValue("Install") is 1;
        }
        catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException) { return false; }
    }

    public static ProgramState State(ShopProgram program) => ShopPrograms.State(program, ShopKitStore.Listed(hidden: true), NetFx3());

    public static ProgramMemory Memory(string stationRoot) => Kept.Read(stationRoot);

    /// <summary>Writes down which programs this Windows has, so that they are known after a format. Cheap when nothing changed.</summary>
    public static ProgramMemory Note(string stationRoot)
    {
        var now = ShopKitStore.Apps();
        try { return Kept.Change(stationRoot, m => m.Learn(DriverPolicyStore.Installation(), now)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("قائمة برامج المحل: ما قدرت احفظها: " + e.Message);
            return Kept.Read(stationRoot).Learn(DriverPolicyStore.Installation(), now);
        }
    }

    /// <summary>What a kit says the old PC had. Said once, when the shop is put back from the kit.</summary>
    public static void Had(string stationRoot, IReadOnlyList<InstalledApp> apps)
    {
        var now = ShopKitStore.Apps();
        Kept.Change(stationRoot, m => m.Learn(DriverPolicyStore.Installation(), now).Had(apps, now));
    }

    public static ProgramMemory Forget(string stationRoot) => Kept.Change(stationRoot, m => m.Forget());

    public static ProgramLook Look(string stationRoot)
    {
        var before = Note(stationRoot).Before;
        return new ProgramLook(ShopPrograms.Rows(ShopKitStore.Listed(hidden: true), NetFx3(), before), ShopPrograms.Others(before),
            ShopToolStore.Read(stationRoot).Tools.Where(t => !File.Exists(t.Path)).ToList());
    }

    // ---------- installing ----------

    private enum Way { Done, Restart, Failed }

    /// <summary>Installs these programs, one after the other. One that does not work does not stop the others.</summary>
    /// <param name="programs">See <see cref="ShopPrograms.Asked"/>.</param>
    public static async Task<JobResult> InstallAsync(string stationRoot, IReadOnlyList<ShopProgram> programs, IJobLog log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(log);
        log.Write(LogKind.Head, "تنصيب برامج المحل");
        var todo = await Task.Run(() => programs.Where(p => State(p) != ProgramState.Here).ToList(), ct).ConfigureAwait(false);
        if (todo.Count == 0) { log.Write(LogKind.Ok, "كل شي اخترته منصّب، ما في شي ناقص"); return JobResult.Done(true); }
        if (new DriveInfo(FormatCheck.SystemRoot).AvailableFreeSpace is var free && free < LeastFree)
        {
            log.Write(LogKind.Bad, "قرص C: شبه مليان (الفاضي " + FormatPlan.Size(free) + "): فضّي عليه شوي وجرّب من جديد");
            return JobResult.Done(false);
        }
        log.Write(LogKind.Info, N(todo.Count) + " برنامج: " + string.Join("، ", todo.Select(p => p.Name)));

        SafeFolder.DeleteOld();
        var ok = new List<ShopProgram>();
        var bad = new List<ShopProgram>();
        bool restart = false;
        using var folder = new SafeFolder();
        IReadOnlyDictionary<string, ListedProgram>? list = null;
        string? noList = null;
        for (int i = 0; i < todo.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var p = todo[i];
            log.Write(LogKind.Head, N(i + 1) + "/" + N(todo.Count) + "  " + p.Name);
            var way = Way.Done;
            try
            {
                if (p.Id == ShopPrograms.NetFx3) way = await NetFx3Async(stationRoot, folder, log, ct).ConfigureAwait(false);
                else
                {
                    if (list is null && noList is null)
                    {
                        log.Write(LogKind.Info, "    عم اقرأ قائمة البرامج الموقّعة من مايكروسوفت…");
                        try { list = await ProgramFetcher.ListAsync(folder.Path, todo.SelectMany(t => t.Parts).Select(x => x.Package).Where(x => x.Length > 0).ToList(), ct).ConfigureAwait(false); }
                        catch (Exception e) when (Said(e, ct) is { } why) { noList = why; }
                    }
                    if (list is null) { log.Write(LogKind.Bad, "    " + noList); way = Way.Failed; }
                    else
                        for (int part = 0; part < p.Parts.Count && way != Way.Failed; part++)
                        {
                            if (ShopPrograms.State(p.Parts[part], ShopKitStore.Listed(hidden: true)) == ProgramState.Here) continue;
                            var one = await PartAsync(stationRoot, p, p.Parts[part], list, folder.Sub(p.Id + "-" + N(part)), log, ct).ConfigureAwait(false);
                            if (one != Way.Done) way = one;
                            restart |= one == Way.Restart;
                        }
                }
            }
            catch (Exception e) when (Said(e, ct) is { } why) { log.Write(LogKind.Bad, "    " + why); way = Way.Failed; }
            restart |= way == Way.Restart;
            if (way != Way.Failed) { ok.Add(p); log.Write(LogKind.Ok, "✔ " + p.Name); }
            else { bad.Add(p); log.Write(LogKind.Warn, "ما تنصّب: " + p.Name + ". صفحته الرسمية تحت"); }
        }

        await Task.Run(() => Note(stationRoot), CancellationToken.None).ConfigureAwait(false);
        log.Write(LogKind.Head, "الخلاصة");
        if (ok.Count > 0) log.Write(LogKind.Ok, "✔ تنصّب " + N(ok.Count) + ": " + string.Join("، ", ok.Select(p => p.Name)));
        if (bad.Count > 0) log.Write(LogKind.Warn, "ما تنصّب " + N(bad.Count) + ": " + string.Join("، ", bad.Select(p => p.Name)));
        if (restart) log.Write(LogKind.Note, "أعد تشغيل الكمبيوتر لما تفضى، ليكمل التنصيب");
        return new JobResult(bad.Count == 0, restart, bad.Take(6).Select(p => new JobLink("url", p.Page, "صفحة " + p.Name)).ToList());
    }

    /// <summary>What went wrong, for the technician; null for what is not ours to swallow.</summary>
    private static string? Said(Exception e, CancellationToken ct) => e switch
    {
        ProgramException => e.Message,
        _ when ct.IsCancellationRequested => null,
        HttpRequestException { StatusCode: { } code } => "الموقع ردّ برمز " + N((int)code) + ". جرّب بعد شوي",
        HttpRequestException => "ما في وصول للموقع: تأكد من النت",
        OperationCanceledException => "التنزيل وقف وما عاد كمّل: تأكد من النت",
        InvalidDataException => "الملف يلي نزل خربان: انرفض",
        IOException or UnauthorizedAccessException => "ما قدرت اكتب الملف: " + e.Message,
        _ => null,
    };

    private static async Task<Way> PartAsync(string stationRoot, ShopProgram program, ProgramPart part, IReadOnlyDictionary<string, ListedProgram> list, string folder, IJobLog log, CancellationToken ct)
    {
        if (!list.TryGetValue(part.Package, out var listed)) throw new ProgramException("مش موجود بقائمة مايكروسوفت اليوم");
        var (installer, version) = await ProgramFetcher.FindAsync(listed, part, ct).ConfigureAwait(false);
        string what = program.Parts.Count > 1 ? " (" + (part.Arch == "x64" ? "64" : "32") + " بت)" : string.Empty;
        log.Write(LogKind.Info, "    عم نزّل النسخة " + version + what + " من " + installer.Url.Host);
        using var setup = await ProgramFetcher.SetupAsync(installer, version, part, folder, log, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return await RunAsync(stationRoot, program.Name, setup.File, part.Args, () => ShopPrograms.State(part, ShopKitStore.Listed(hidden: true)) == ProgramState.Here, log, ct).ConfigureAwait(false);
    }

    /// <summary>Runs an installer to its end and then asks Windows whether the program is there: only that counts.</summary>
    private static async Task<Way> RunAsync(string stationRoot, string name, string file, string args, Func<bool> here, IJobLog log, CancellationToken ct)
    {
        for (int round = 1; ; round++)
        {
            // the job began with no tool open, but the download took minutes
            await SetupRunner.WhenClosedAsync(() => ShopToolStore.Open(stationRoot), OpenLook, log, ct).ConfigureAwait(false);
            if (round == 1) log.Write(LogKind.Progress, "    عم ينصّب…");
            var (code, late) = await SetupRunner.RunAsync(file, args, SetupLimit, () => log.Write(LogKind.Note, "    بخلّي " + name + " يكمّل تنصيبه وبعدين بوقف"), ct).ConfigureAwait(false);
            if (late) { log.Write(LogKind.Bad, "    التنصيب ما خلص بـ " + N((int)SetupLimit.TotalMinutes) + " دقيقة: وقّفته"); return Way.Failed; }
            var end = ShopPrograms.End(code);
            if (end == SetupEnd.Busy && round < BusyTries)
            {
                if (round == 1) log.Write(LogKind.Info, "    ويندوز عم ينصّب شي تاني هلّق، بستنّاه…");
                await Task.Delay(BusyWait, ct).ConfigureAwait(false);
                continue;
            }
            // some installers hand the work to another process and end at once
            var until = DateTime.UtcNow + (end is SetupEnd.Failed or SetupEnd.Refused or SetupEnd.Busy ? TimeSpan.FromSeconds(3) : ListWait);
            bool seen;
            while (!(seen = here()) && DateTime.UtcNow < until) await Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
            if (seen) return end == SetupEnd.Restart ? Way.Restart : Way.Done;
            log.Write(LogKind.Bad, "    " + end switch
            {
                SetupEnd.Newer => "المنصّب بيقول في نسخة تانية منه منصّبة",
                SetupEnd.Busy => "ويندوز ضل عم ينصّب شي تاني: جرّب بعد ما يخلص",
                SetupEnd.Refused => "انرفض التنصيب (رمز " + N(code) + ")",
                SetupEnd.Failed => "المنصّب وقف برمز " + N(code),
                _ => "المنصّب خلص، بس ما ظهر البرنامج بقائمة ويندوز",
            });
            return Way.Failed;
        }
    }

    // ---------- .NET Framework 3.5 ----------

    private static async Task<Way> NetFx3Async(string stationRoot, SafeFolder folder, IJobLog log, CancellationToken ct)
    {
        if (DriverPolicyStore.Build() >= NoNetFx3)
        {
            log.Write(LogKind.Info, "    بهالويندوز صار برنامج لحاله: عم نزّله من مايكروسوفت");
            using var setup = await ProgramFetcher.FromMicrosoftAsync(NetFx3Setup, folder.Sub(ShopPrograms.NetFx3), log, ct).ConfigureAwait(false);
            return await RunAsync(stationRoot, ".NET 3.5", setup.File, "/quiet /norestart", NetFx3, log, ct).ConfigureAwait(false);
        }
        log.Write(LogKind.Progress, "    ويندوز عم يجيبه من Windows Update. ممكن ياخد دقيقة وممكن نص ساعة، وويندوز ما بيبيّن شي لحتى يخلص…");
        // one, eleven and fifteen minutes of silence were measured on real Windows: long enough to look dead
        var clock = Stopwatch.StartNew();
        await using var beat = new Timer(_ => log.Write(LogKind.Info, "    لسّا عم يشتغل (" + N((int)clock.Elapsed.TotalMinutes) + " دقيقة)…"), null, StillThere, StillThere);
        var r = await ProcessRunner.RunAsync(Sys("dism.exe"), ["/Online", "/Enable-Feature", "/FeatureName:NetFx3", "/All", "/NoRestart", "/Quiet"], FeatureLimit, ProcessRunner.Oem, ct).ConfigureAwait(false);
        if (r.TimedOut) { log.Write(LogKind.Bad, "    ما خلص بـ " + N((int)FeatureLimit.TotalMinutes) + " دقيقة. غالباً ويندوز أبديت معلّق: شغّل «تصفير ويندوز أبديت» من صفحة الأعطال وجرّب من جديد"); return Way.Failed; }
        if (RepairResult.DismOk(r.ExitCode) && (NetFx3() || r.ExitCode == 3010)) return r.ExitCode == 3010 ? Way.Restart : Way.Done;
        log.Write(LogKind.Bad, "    ويندوز ما قدر يجيبه (رمز 0x" + r.ExitCode.ToString("X8", CultureInfo.InvariantCulture) + "): تأكد من النت، أو شغّل «تصفير ويندوز أبديت» من صفحة الأعطال وجرّب من جديد");
        return Way.Failed;
    }
}

/// <summary>Runs an installer without a window.</summary>
internal static class SetupRunner
{
    /// <summary>
    /// Waits until no flashing tool of the technician's list is open: a silent installer closes whatever uses a file it
    /// replaces, also a tool in the middle of a phone. The stop button ends the wait.
    /// </summary>
    /// <param name="open">The tools that are open now.</param>
    public static async Task WhenClosedAsync(Func<IReadOnlyList<string>> open, TimeSpan every, IJobLog log, CancellationToken ct)
    {
        for (string told = string.Empty; ;)
        {
            ct.ThrowIfCancellationRequested();
            string names = string.Join("، ", open());
            if (names.Length == 0) return;
            if (names != told) log.Write(LogKind.Warn, "    " + names + " مفتوحة: بستنّى لتخلّص شغلك وتسكّرها، وبعدين بكمّل التنصيب لحالي");
            told = names;
            await Task.Delay(every, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits for its end. An installer is never cut off by the stop button: half a program is worse than one too many.
    /// </summary>
    /// <param name="args">Written as the installer wants them: some have quotes no general rule would make.</param>
    /// <param name="onStop">Told once when the technician wants to stop while it still runs.</param>
    public static async Task<(int Code, bool Late)> RunAsync(string file, string args, TimeSpan limit, Action onStop, CancellationToken ct)
    {
        bool msi = file.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo(msi ? Path.Combine(Environment.SystemDirectory, "msiexec.exe") : file, msi ? "/i \"" + file + "\" " + args : args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(file)!,
        };
        Process p;
        try { p = Process.Start(psi) ?? throw new ProgramException("برنامج التنصيب ما اشتغل"); }
        catch (System.ComponentModel.Win32Exception e) { throw new ProgramException("برنامج التنصيب ما اشتغل: " + e.Message); }
        using (p)
        {
            using var stop = ct.Register(onStop);
            using var clock = new CancellationTokenSource(limit);
            try { await p.WaitForExitAsync(clock.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                return (-1, true);
            }
            return (p.ExitCode, false);
        }
    }
}
