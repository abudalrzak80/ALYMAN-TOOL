using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>
/// The programs on the desktop. What the technician sees as one desktop is two folders: the user's own, and the one for
/// all users, where many installers put their icon. Windows' file picker shows only the first under "Desktop", so a tool
/// whose icon is in the second looks missing there; here both are read.
/// </summary>
public static class DesktopPrograms
{
    /// <summary>The desktop folder for all users (C:\Users\Public\Desktop); empty when there is none.</summary>
    public static string Shared => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

    public static IReadOnlyList<DesktopProgram> Read() => Read([Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Shared]);

    /// <summary>The programs and the shortcuts to programs that lie in these folders; a shortcut whose program is gone is left out.</summary>
    internal static IReadOnlyList<DesktopProgram> Read(IEnumerable<string> folders)
    {
        var all = new List<DesktopProgram>();
        foreach (string dir in folders.Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (string f in files)
            {
                string? exe = Path.GetExtension(f).ToUpperInvariant() switch { ".LNK" => Target(f), ".EXE" => f, _ => null };
                if (ShopTools.IsExePath(exe) && File.Exists(exe)) all.Add(new DesktopProgram(Path.GetFileNameWithoutExtension(f), exe!));
            }
        }
        return all;
    }

    /// <summary>The file a shortcut opens; null when it opens something else or cannot be read.</summary>
    public static string? Target(string lnk)
    {
        try { return (Installed(lnk) ?? Linked(lnk)) is { Length: > 0 } t ? OfThisWindows(t) : null; }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidCastException) { return null; }   // a broken .lnk
    }

    /// <summary>A shortcut made by Windows Installer names a product, not a file: Windows Installer says where its program is.</summary>
    internal static string? Installed(string lnk)
    {
        var product = new char[39];
        var feature = new char[39];
        var component = new char[39];
        if (NativeMethods.MsiGetShortcutTargetW(lnk, product, feature, component) != 0) return null;
        var path = new char[1024];
        int size = path.Length;
        return NativeMethods.MsiGetComponentPathW(product, component, path, ref size) == NativeMethods.InstalledHere ? new string(path, 0, size) : null;
    }

    private static string Linked(string lnk)
    {
        object link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), throwOnError: true)!)!;
        IntPtr text = Marshal.AllocCoTaskMem(2 * 1024);
        try
        {
            ((IPersistFile)link).Load(lnk, 0);
            Marshal.WriteInt16(text, 0);
            ((IShellLinkW)link).GetPath(text, 1024, IntPtr.Zero, 0);
            return Marshal.PtrToStringUni(text) ?? string.Empty;
        }
        finally { Marshal.FreeCoTaskMem(text); Marshal.FinalReleaseComObject(link); }
    }

    /// <summary>A 32-bit installer writes %ProgramFiles%, which is the other folder for a 64-bit program such as this one.</summary>
    private static string OfThisWindows(string path)
    {
        string big = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\", small = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) + "\\";
        if (!path.StartsWith(big, StringComparison.OrdinalIgnoreCase) || File.Exists(path)) return path;
        string other = small + path[big.Length..];
        return File.Exists(other) ? other : path;
    }

    /// <summary>ShObjIdl.h, only up to the one method used.</summary>
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(IntPtr file, int size, IntPtr findData, uint flags);
    }

    private static class NativeMethods
    {
        /// <summary>INSTALLSTATE_LOCAL: on this PC's disk.</summary>
        public const int InstalledHere = 3;

#pragma warning disable SYSLIB1054 // two plain calls; LibraryImport would need unsafe code for the whole project
        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint MsiGetShortcutTargetW(string shortcut, [Out] char[] product, [Out] char[] feature, [Out] char[] component);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int MsiGetComponentPathW(char[] product, char[] component, [Out] char[] path, ref int size);
#pragma warning restore SYSLIB1054
    }
}
