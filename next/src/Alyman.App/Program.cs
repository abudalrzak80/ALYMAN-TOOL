using Alyman.Windows;

namespace Alyman.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length == 1 && args[0] == "--new-update-key") { AppUpdate.WriteNewKey(); return; }
        if (AppUpdate.ExePath is { } exe) Updater.CleanUp(exe);
        Application.Run(new MainForm());
    }
}
