using System.Security.AccessControl;
using System.Security.Principal;

namespace Alyman.Windows;

/// <summary>
/// A new folder only administrators and Windows itself can look into or write to, gone again when it is disposed. What
/// is downloaded there and checked is what gets run: a program of an ordinary user cannot swap the file, nor put a DLL
/// beside it for the installer to load.
/// </summary>
internal sealed class SafeFolder : IDisposable
{
    private const string Prefix = "ALYMAN-Setup-";
    public string Path { get; }

    private static string Root => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    public SafeFolder()
    {
        Path = System.IO.Path.Combine(Root, Prefix + Guid.NewGuid().ToString("N"));
        var rules = new DirectorySecurity();
        rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            rules.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        rules.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        new DirectoryInfo(Path).Create(rules);
    }

    /// <summary>A folder in it.</summary>
    public string Sub(string name) => Directory.CreateDirectory(System.IO.Path.Combine(Path, name)).FullName;

    /// <summary>Folders an earlier run could not delete, because an installer still had a file open.</summary>
    public static void DeleteOld()
    {
        try
        {
            foreach (var d in new DirectoryInfo(Root).EnumerateDirectories(Prefix + "*").Where(d => d.CreationTimeUtc < DateTime.UtcNow.AddHours(-12)).ToList()) Delete(d.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Delete(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose() => Delete(Path);
}
