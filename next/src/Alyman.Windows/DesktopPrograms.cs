using System.Globalization;
using System.Reflection;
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
        try
        {
            string t = Linked(lnk);
            // an icon of Windows Installer names a product: what stands in it is nothing, or a stub that only carries the picture
            if (t.Length == 0 || t.StartsWith(Stubs, StringComparison.OrdinalIgnoreCase)) t = Installed(lnk) ?? string.Empty;
            return t.Length > 0 ? OfThisWindows(t) : null;
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidCastException) { return null; }   // a broken .lnk
    }

    private static readonly string Stubs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer") + "\\";

    /// <summary>The program behind an icon of Windows Installer, by what it keeps about the product; null when it is not one of its own.</summary>
    private static string? Installed(string lnk)
    {
        if (Type.GetTypeFromProgID("WindowsInstaller.Installer") is not { } type || Activator.CreateInstance(type) is not { } msi) return null;
        var used = new List<object> { msi };
        object? Ask(object of, string what, params object[] with)
        {
            object? r = of.GetType().InvokeMember(what, BindingFlags.GetProperty | BindingFlags.InvokeMethod, null, of, with, CultureInfo.InvariantCulture);
            if (r is not null && Marshal.IsComObject(r)) used.Add(r);
            return r;
        }
        string Text(object? record, int field) => record is null ? string.Empty : Ask(record, "StringData", field) as string ?? string.Empty;
        try
        {
            object? target = Ask(msi, "ShortcutTarget", lnk);
            string product = Text(target, 1), feature = Text(target, 2), component = Text(target, 3);
            if (product.Length == 0) return null;
            if (component.Length == 0 && !feature.Contains('\'', StringComparison.Ordinal))
            {
                // left out when the feature has one component only: the product's own package, which Windows keeps, says which
                object package = Ask(msi, "OpenDatabase", Ask(msi, "ProductInfo", product, "LocalPackage")!, 0)!;
                object view = Ask(package, "OpenView", "SELECT `Component`.`ComponentId` FROM `FeatureComponents`, `Component` WHERE `FeatureComponents`.`Component_` = `Component`.`Component` AND `FeatureComponents`.`Feature_` = '" + feature + "'")!;
                _ = Ask(view, "Execute");
                component = Text(Ask(view, "Fetch"), 1);
            }
            return component.Length == 0 ? null : Ask(msi, "ComponentPath", product, component) as string;
        }
        catch (Exception e) when (e is COMException or TargetInvocationException) { return null; }      // not its own, or it does not know it any more
        finally { for (int i = used.Count - 1; i >= 0; i--) Marshal.FinalReleaseComObject(used[i]); }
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
}
