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
        if (AppUpdate.ExePath is { } exe)
        {
            var start = Updater.Startup(exe);
            if (start.State == StartupState.Trial) AppLog.Info("تجربة النسخة الجديدة " + start.Version);
            if (start.State == StartupState.RolledBack)
            {
                AppLog.Warn($"النسخة {start.Version} لم تفتح {Updater.MaxTrialStarts} مرات، رجعت النسخة السابقة");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose();
                return;
            }
        }
        Application.Run(new MainForm());
        AppLog.Info("إغلاق");
    }
}
