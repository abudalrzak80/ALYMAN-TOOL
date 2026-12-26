using Alyman.Windows;

namespace Alyman.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length == 1 && args[0] == "--new-update-key") { AppUpdate.WriteNewKey(spare: false); return; }
        if (args.Length == 1 && args[0] == "--new-backup-key") { AppUpdate.WriteNewKey(spare: true); return; }
        // ALYMAN.exe --selftest [report.json]: no window, no single-instance lock; the exit code says whether any part broke
        if (args.Length >= 1 && args[0] == Alyman.Core.Pc.SelfTest.Arg) { Environment.ExitCode = SelfTestRunner.RunFromCommandLine(args); return; }
        // started from the network stick, on a customer's PC: its own small window, and nothing of it stays on that PC
        if (NetStickDoctor.StickOf(Environment.ProcessPath) is { } stick) { RunStick(stick); return; }
        // the new version, started from ALYMAN.exe.next at a restart: put itself in place, then start that copy
        if (args.Length >= 2 && args[0] == Updater.ApplyArg) { ApplyUpdate(args); return; }

        // one copy only: opened again by mistake, it says so and brings the open window to the front.
        // A copy started by the program itself (after an update) waits for the old one to finish closing.
        bool restarted = Array.IndexOf(args, SingleInstance.RestartArg) >= 0;
        // --tray: started at logon (or after a quiet update in the background): straight to the icon beside the clock
        bool tray = Array.IndexOf(args, Alyman.Core.Pc.StartupTask.TrayArg) >= 0;
        using var single = SingleInstance.TryTake(SingleInstance.Name, restarted ? SingleInstance.RestartWait : TimeSpan.Zero);
        if (single is null)
        {
            // already running (often hidden beside the clock): opening it again just brings that window back
            if (!tray) MainForm.WakeOpenCopy();
            return;
        }

        // the log goes next to the exe (C:\ALYMAN\logs); when that folder is read-only, to the user's AppData
        AppLog.Start(
            Path.Combine(AppContext.BaseDirectory, "logs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ALYMAN", "logs"));
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            AppLog.Error("خطأ في الواجهة", e.Exception);
            MessageBox.Show("حدث خطأ غير متوقّع، وسُجّل في ملف السجل.\n" + e.Exception.Message, "ALYMAN",
                MessageBoxButtons.OK, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Error("خطأ أوقف البرنامج", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { AppLog.Error("خطأ في مهمة خلفية", e.Exception); e.SetObserved(); };

        AppLog.Info($"تشغيل v{AppUpdate.Current.ToString(3)} على {Environment.MachineName} ({Environment.OSVersion.VersionString})");
        bool onTrial = false;
        if (AppUpdate.ExePath is { } exe)
        {
            // a new version waits beside this exe (staged while it ran, then the app was closed): it takes over now
            if (Updater.TakeStaged(exe) is { } next)
            {
                AppLog.Info("نسخة " + next + " جاهزة: تركيبها قبل الفتح");
                StartNext(exe, next, tray);
                return;
            }
            var start = Updater.Startup(exe);
            onTrial = start.State == StartupState.Trial;
            if (start.State == StartupState.Trial) AppLog.Info("تجربة النسخة الجديدة " + start.Version);
            if (start.State == StartupState.RolledBack)
            {
                AppLog.Warn($"النسخة {start.Version} لم تفتح {Updater.MaxTrialStarts} مرات، رجعت النسخة السابقة");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
                { UseShellExecute = true, Arguments = SingleInstance.RestartArg + (tray ? " " + Alyman.Core.Pc.StartupTask.TrayArg : string.Empty) })?.Dispose();
                return;
            }
        }
        Application.Run(new MainForm(onTrial, tray));
        AppLog.Info("إغلاق");
    }

    private static void RunStick(string stick)
    {
        using var single = SingleInstance.TryTake(@"Local\ALYMAN-NET-stick", TimeSpan.Zero);
        if (single is null) return;                                                  // its window is open already
        AppLog.Start(Path.Combine(stick, Alyman.Core.Pc.NetStick.LogsName));         // on the stick or, when that is write-protected, nowhere
        AppLog.Info($"فلاشة الشبكة v{AppUpdate.Current.ToString(3)} ({Environment.OSVersion.VersionString})");      // not whose PC it is
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => AppLog.Error("خطأ بنافذة الفلاشة", e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { AppLog.Error("خطأ في مهمة خلفية", e.Exception); e.SetObserved(); };
        Application.Run(new NetStickForm(stick));
        NetStickDoctor.LeaveNothing();
        AppLog.Info("إغلاق");
    }

    /// <summary>
    /// Starts the new version from ALYMAN.exe.next to put itself in place (see Updater). Never renames this running
    /// exe: the new process does the swap once this one has ended.
    /// </summary>
    internal static void StartNext(string exe, string version, bool tray)
    {
        string args = Updater.ApplyArg + " " + version + " " + SingleInstance.RestartArg + (tray ? " " + Alyman.Core.Pc.StartupTask.TrayArg : string.Empty);
        // not through the shell: ".next" is no extension Windows runs, CreateProcess runs it as the exe it is
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe + ".next", args)
        { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? string.Empty })?.Dispose();
    }

    /// <summary>
    /// ALYMAN.exe.next --apply-update &lt;version&gt; [--restarted] [--tray]: waits for the old version to end, swaps
    /// itself in (the old exe stays as .old for the trial) and starts the exe under its real name.
    /// </summary>
    private static void ApplyUpdate(string[] args)
    {
        AppLog.Start(Path.Combine(AppContext.BaseDirectory, "logs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ALYMAN", "logs"));
        string? next = Environment.ProcessPath;
        string version = args[1];
        if (next is null || !next.EndsWith(".next", StringComparison.OrdinalIgnoreCase) || !Updater.IsVersion(version)) return;
        string exe = next[..^".next".Length];
        using (var wait = SingleInstance.TryTake(SingleInstance.Name, SingleInstance.RestartWait))
        {
            if (wait is null) { AppLog.Warn("التحديث: النسخة القديمة ما سكّرت، بيتركّب بالفتحة الجاية"); File.WriteAllText(next + ".ver", version); return; }
            bool ok = Updater.ApplyStaged(next, version);
            if (ok) AppLog.Info("انركّبت النسخة " + version);
            else AppLog.Warn("ما قدرت ركّب النسخة " + version + "، النسخة السابقة باقية");
        }
        bool tray = Array.IndexOf(args, Alyman.Core.Pc.StartupTask.TrayArg) >= 0;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
        { UseShellExecute = true, Arguments = SingleInstance.RestartArg + (tray ? " " + Alyman.Core.Pc.StartupTask.TrayArg : string.Empty) })?.Dispose();
    }
}
