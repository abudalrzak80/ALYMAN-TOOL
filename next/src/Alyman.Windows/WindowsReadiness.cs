using Alyman.Core.Pc;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>Reads <see cref="WindowsFacts"/> from the registry. Read-only.</summary>
public static class WindowsReadiness
{
    public static WindowsFacts Read()
    {
        int build = 0, ubr = 0;
        string edition = string.Empty;
        using (var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
        {
            _ = int.TryParse(cv?.GetValue("CurrentBuildNumber") as string, out build);
            if (cv?.GetValue("UBR") is int u) ubr = u;
            edition = cv?.GetValue("EditionID") as string ?? string.Empty;
        }
        if (build == 0) build = Environment.OSVersion.Version.Build;

        // enrolled PCs carry the channel here; an unenrolled PC either has no value or EnablePreviewBuilds = 0
        string? branch = null;
        bool left = false;
        using (var a = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WindowsSelfHost\Applicability"))
        {
            string? name = a?.GetValue("BranchName") as string;
            bool off = a?.GetValue("EnablePreviewBuilds") is int e && e == 0;
            if (!string.IsNullOrWhiteSpace(name) && !off) branch = name;
            left = !string.IsNullOrWhiteSpace(name) && off;
        }

        return new WindowsFacts(
            build, ubr, branch,
            Dword(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled") is { } hv ? hv == 1 : false,
            Dword(@"SYSTEM\CurrentControlSet\Control\CI\Policy", "VerifiedAndReputablePolicyState"),
            Dword(@"SYSTEM\CurrentControlSet\Control\CI\Config", "VulnerableDriverBlocklistEnable") is { } bl ? bl == 1 : null,
            Dword(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") is { } sb ? sb == 1 : null,
            Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control") is { } c
                ? Using(c, k => (k.GetValue("SystemStartOptions") as string ?? string.Empty).Contains("TESTSIGNING", StringComparison.OrdinalIgnoreCase))
                : null,
            left, edition);
    }

    private static int? Dword(string path, string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(path);
        return k?.GetValue(name) is int v ? v : null;
    }

    private static bool? Using(RegistryKey k, Func<RegistryKey, bool> f)
    {
        using (k) return f(k);
    }
}
