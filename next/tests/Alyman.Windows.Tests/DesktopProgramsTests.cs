using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Alyman.Windows.Tests;

public sealed class DesktopProgramsTests
{
    /// <summary>As an installer makes one. (Windows' scripting, which is shorter, refuses a path with Arabic in it.)</summary>
    private static void Link(string lnk, string target)
    {
        object link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
        ((IShellLinkW)link).SetPath(target);
        ((IPersistFile)link).Save(lnk, true);
        Marshal.FinalReleaseComObject(link);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(); void GetIDList(); void SetIDList(); void GetDescription(); void SetDescription(); void GetWorkingDirectory(); void SetWorkingDirectory();
        void GetArguments(); void SetArguments(); void GetHotkey(); void SetHotkey(); void GetShowCmd(); void SetShowCmd(); void GetIconLocation(); void SetIconLocation();
        void SetRelativePath(); void Resolve();      // only their places count: the one used is the eighteenth
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    /// <summary>An icon for all users is in a folder of its own; the technician sees one desktop.</summary>
    [Fact]
    public void Both_folders_of_the_desktop_are_read_and_shortcuts_are_followed()
    {
        if (!OperatingSystem.IsWindows()) return;
        string root = Directory.CreateTempSubdirectory("alyman-desk-").FullName;
        try
        {
            string own = Directory.CreateDirectory(Path.Combine(root, "own")).FullName, shared = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
            string tools = Directory.CreateDirectory(Path.Combine(root, "أدوات")).FullName;
            string dft = Path.Combine(tools, "DFTPRO.exe"), gone = Path.Combine(tools, "gone.exe"), text = Path.Combine(tools, "imei.txt");
            foreach (string f in new[] { dft, gone, text, Path.Combine(own, "Phoenix.exe") }) File.WriteAllText(f, "x");
            Link(Path.Combine(shared, "DFTPRO.lnk"), dft);
            Link(Path.Combine(own, "gone.lnk"), gone);
            Link(Path.Combine(own, "IMEI.lnk"), text);
            File.Delete(gone);
            File.WriteAllText(Path.Combine(own, "broken.lnk"), "not a shortcut");
            File.Move(Path.Combine(shared, "DFTPRO.lnk"), Path.Combine(shared, "أداة DFT.lnk"));

            var found = DesktopPrograms.Read([own, shared, Path.Combine(root, "not there"), string.Empty]);
            Assert.Equal([("Phoenix", Path.Combine(own, "Phoenix.exe")), ("أداة DFT", dft)], found.Select(p => (p.Name, p.Path)));
            Assert.Null(DesktopPrograms.Target(Path.Combine(own, "broken.lnk")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_shortcut_of_a_32_bit_installer_is_found_in_its_own_folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        string small = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), big = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string exe = Path.Combine(small, @"Microsoft\Edge\Application\msedge.exe"), written = big + exe[small.Length..];
        if (!File.Exists(exe) || File.Exists(written)) return;
        string root = Directory.CreateTempSubdirectory("alyman-desk-").FullName;
        try
        {
            string lnk = Path.Combine(root, "tool.lnk");
            Link(lnk, written);
            Assert.Equal(exe, DesktopPrograms.Target(lnk), ignoreCase: true);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>Whatever stands in this PC's Start menu is read to the end, and what Windows Installer put there leads to a program, not to its icon stub.</summary>
    [Fact]
    public void Every_shortcut_of_this_pc_is_read()
    {
        if (!OperatingSystem.IsWindows()) return;
        string stubs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer");
        var all = Directory.GetFiles(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "*.lnk", SearchOption.AllDirectories).Concat(Directory.GetFiles(DesktopPrograms.Shared, "*.lnk"))
            .Select(f => (Name: Path.GetFileName(f), Target: DesktopPrograms.Target(f), Kept: DesktopPrograms.Installed(f))).ToList();
        foreach (var (name, target, kept) in all) Console.WriteLine($"{name} -> {target}{(kept is null ? "" : "  (Windows Installer)")}");
        Assert.NotEmpty(all);
        Assert.Contains(all, x => x.Target is not null && File.Exists(x.Target));
        Assert.All(all.Where(x => x.Kept is not null), x => Assert.False(x.Target!.StartsWith(stubs, StringComparison.OrdinalIgnoreCase), x.Target));
    }
}
