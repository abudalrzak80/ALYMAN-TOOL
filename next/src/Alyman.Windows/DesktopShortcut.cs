using System.Runtime.InteropServices;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// Keeps the desktop shortcut of the program right (see <see cref="ShortcutPlan"/>): the program's own icon,
/// pointing at the running exe. Runs once at every start; never throws.
/// </summary>
public static class DesktopShortcut
{
    /// <summary>Bumped when the exe gets a new icon: Windows is then told to redraw the icons it has cached.</summary>
    private const string IconVersion = "2";

    private static string StateDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ALYMAN");

    /// <summary>What was done, for the log; empty when nothing changed.</summary>
    public static string Ensure(string exe)
    {
        try
        {
            string made = Path.Combine(StateDir, "desktop-shortcut.txt"), icon = Path.Combine(StateDir, "icon-version.txt");
            var shell = Type.GetTypeFromProgID("WScript.Shell");
            if (shell is null) return string.Empty;
            dynamic ws = Activator.CreateInstance(shell)!;
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var found = new List<ShortcutInfo>();
                foreach (string dir in new[] { desktop, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) }
                             .Where(d => d.Length > 0 && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    foreach (string lnk in Directory.EnumerateFiles(dir, "*.lnk"))
                    {
                        try
                        {
                            dynamic sc = ws.CreateShortcut(lnk);
                            found.Add(new ShortcutInfo(lnk, (string)sc.TargetPath ?? string.Empty, (string)sc.IconLocation ?? string.Empty));
                        }
                        catch (COMException) { }      // a broken .lnk: not ours to judge
                    }
                }
                string root = Path.GetPathRoot(exe) ?? string.Empty;
                bool fixedDrive = root.Length > 0 && new DriveInfo(root).DriveType == DriveType.Fixed;
                bool install = ShortcutPlan.IsInstallPlace(exe, fixedDrive, Path.GetTempPath());
                var work = ShortcutPlan.Decide(exe, found, File.Exists, File.Exists(made), install);

                var done = new List<string>();
                foreach (var s in work.Fix)
                {
                    try { Save(ws, s.Path, exe); done.Add("صُحّحت أيقونة «" + Path.GetFileNameWithoutExtension(s.Path) + "» على سطح المكتب"); }
                    catch (Exception e) when (e is COMException or UnauthorizedAccessException or IOException) { }   // e.g. the public desktop needs admin
                }
                if (work.Create && desktop.Length > 0)
                {
                    Save(ws, Path.Combine(desktop, ShortcutPlan.Name), exe);
                    Directory.CreateDirectory(StateDir);
                    File.WriteAllText(made, exe);
                    done.Add("أُضيفت أيقونة «ALYMAN TOOL» على سطح المكتب");
                }
                bool newIcon = !File.Exists(icon) || File.ReadAllText(icon).Trim() != IconVersion;
                if (done.Count > 0 || newIcon)
                {
                    NativeMethods.SHChangeNotify(NativeMethods.ShcneAssocChanged, NativeMethods.ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
                    Directory.CreateDirectory(StateDir);
                    File.WriteAllText(icon, IconVersion);
                }
                return string.Join(" · ", done);
            }
            finally
            {
                Marshal.FinalReleaseComObject(ws);
            }
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or InvalidCastException
                                      or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or ArgumentException)
        {
            return string.Empty;
        }
    }

    private static void Save(dynamic ws, string lnk, string exe)
    {
        dynamic sc = ws.CreateShortcut(lnk);
        sc.TargetPath = exe;
        sc.WorkingDirectory = Path.GetDirectoryName(exe);
        sc.IconLocation = ShortcutPlan.IconFor(exe);
        sc.Description = "ALYMAN TOOL — اليمان للاتصالات";
        sc.Save();
    }

    private static class NativeMethods
    {
        public const int ShcneAssocChanged = 0x08000000;
        public const uint ShcnfIdList = 0;

#pragma warning disable SYSLIB1054 // one plain call; LibraryImport would need unsafe code for the whole project
        [DllImport("shell32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
#pragma warning restore SYSLIB1054
    }
}
