using System.IO.Compression;
using Alyman.Core;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>The vault end to end on a throw-away station folder, with a real MediaTek package.</summary>
public sealed class VaultStoreTests : IDisposable
{
    private sealed class Log : IJobLog { public List<string> Lines { get; } = []; public void Write(LogKind kind, string text) => Lines.Add(text); }

    private readonly string _station = Path.Combine(Path.GetTempPath(), "alyman-vault-" + Guid.NewGuid().ToString("N"));
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "mtk");
    private static readonly IReadOnlyList<string> Preloader = AutoHeal.Keys([@"USB\VID_0E8D&PID_2000&REV_0100"]);

    public void Dispose() { if (Directory.Exists(_station)) Directory.Delete(_station, recursive: true); }

    private void Drop(string name)
    {
        string dir = Path.Combine(VaultStore.Inbox(_station), name);
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.EnumerateFiles(Fixture)) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
    }

    [Fact]
    public async Task Imports_finds_refuses_when_changed_and_removes()
    {
        Drop("MTK VCOM");
        var log = new Log();
        var r = await VaultStore.ImportAsync(_station, log, CancellationToken.None);
        Assert.True(r.Ok, string.Join("\n", log.Lines));
        Assert.Empty(Directory.EnumerateFileSystemEntries(VaultStore.Inbox(_station)));   // moved out of the inbox

        var pkg = Assert.Single(VaultStore.Read(_station).Packages);
        Assert.Equal("MTK VCOM", pkg.Name);
        Assert.Equal(2, pkg.Files.Count);
        Assert.Contains(pkg.HardwareIds, id => id.Contains("Pid_2000", StringComparison.OrdinalIgnoreCase));
        // the real WHQL catalog is only judged by Windows itself; elsewhere nothing can vouch for it
        Assert.Equal(OperatingSystem.IsWindows() ? VaultSignature.Whql : VaultSignature.NotSigned, pkg.Signature);

        var hit = Assert.Single(VaultStore.FindFor(_station, Preloader, log, CancellationToken.None));
        Assert.EndsWith("cdc-acm.inf", hit.Inf, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(VaultStore.FindFor(_station, AutoHeal.Keys([@"USB\VID_05C6&PID_9008"]), log, CancellationToken.None));

        // the shared search returns it first, labelled with its signature, and does not list it twice
        Directory.CreateDirectory(Path.Combine(_station, "Drivers", "Other"));
        File.Copy(Path.Combine(Fixture, "cdc-acm.inf"), Path.Combine(_station, "Drivers", "Other", "cdc-acm.inf"));
        var local = LocalDrivers.Find(_station, Preloader, log, CancellationToken.None);
        Assert.Equal(2, local.Count);
        Assert.NotNull(local[0].Signature);
        Assert.Null(local[1].Signature);

        // a box tool rewrites the INF: the package is refused, never installed
        string inf = Path.Combine(VaultStore.Root(_station), "MTK VCOM", "cdc-acm.inf");
        File.AppendAllText(inf, "\n; changed");
        Assert.Contains("تغيّر: cdc-acm.inf", VaultStore.Check(_station, pkg, CancellationToken.None));
        Assert.Empty(VaultStore.FindFor(_station, Preloader, log, CancellationToken.None));
        Assert.Contains(log.Lines, l => l.Contains("انرفضت", StringComparison.Ordinal));
        Assert.False((await VaultStore.VerifyAsync(_station, new Log(), CancellationToken.None)).Ok);

        // a new DLL dropped next to it is a change too
        File.WriteAllText(inf, File.ReadAllText(inf).Replace("\n; changed", string.Empty, StringComparison.Ordinal));
        Assert.Empty(VaultStore.Check(_station, pkg, CancellationToken.None));
        File.WriteAllText(Path.Combine(VaultStore.Root(_station), "MTK VCOM", "hook.dll"), "x");
        Assert.Contains("ملف جديد: hook.dll", VaultStore.Check(_station, pkg, CancellationToken.None));

        Assert.True(VaultStore.Remove(_station, "mtk vcom", new Log()).Ok);
        Assert.Empty(VaultStore.Read(_station).Packages);
        Assert.False(Directory.Exists(Path.Combine(VaultStore.Root(_station), "MTK VCOM")));
        Assert.False(VaultStore.Remove(_station, "MTK VCOM", new Log()).Ok);
    }

    [Fact]
    public async Task Zip_and_same_name_get_their_own_package_and_non_drivers_stay_in_the_inbox()
    {
        Drop("MTK VCOM");
        string inbox = VaultStore.Inbox(_station);
        string zipSrc = Path.Combine(_station, "zipsrc");
        Directory.CreateDirectory(zipSrc);
        foreach (var f in Directory.EnumerateFiles(Fixture)) File.Copy(f, Path.Combine(zipSrc, Path.GetFileName(f)));
        ZipFile.CreateFromDirectory(zipSrc, Path.Combine(inbox, "MTK VCOM.zip"));
        File.WriteAllText(Path.Combine(inbox, "setup.exe"), "not a driver");
        Directory.CreateDirectory(Path.Combine(inbox, "docs"));
        File.WriteAllText(Path.Combine(inbox, "docs", "readme.txt"), "no inf here");

        var log = new Log();
        var r = await VaultStore.ImportAsync(_station, log, CancellationToken.None);
        Assert.False(r.Ok);   // two were skipped
        var names = VaultStore.Read(_station).Packages.Select(p => p.Name).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["MTK VCOM", "MTK VCOM (2)"], names);
        Assert.True(File.Exists(Path.Combine(inbox, "setup.exe")));
        Assert.True(Directory.Exists(Path.Combine(inbox, "docs")));
        Assert.False(File.Exists(Path.Combine(inbox, "MTK VCOM.zip")));
        Assert.Empty(Directory.EnumerateDirectories(VaultStore.Root(_station), "_unzip_*"));
    }

    [Fact]
    public void A_broken_or_hostile_manifest_never_reaches_outside_the_vault()
    {
        Directory.CreateDirectory(VaultStore.Root(_station));
        File.WriteAllText(Path.Combine(VaultStore.Root(_station), Vault.ManifestName), "{ not json");
        Assert.Empty(VaultStore.Read(_station).Packages);

        File.WriteAllText(Path.Combine(VaultStore.Root(_station), Vault.ManifestName),
            """{"version":1,"packages":[{"name":"x","folder":"..\\..\\Windows","addedAt":"2026-01-01T00:00:00","signature":0,"hardwareIds":["USB\\VID_0E8D&PID_2000"],"files":[]},{"name":"y","folder":null}]}""");
        var m = VaultStore.Read(_station);
        var bad = Assert.Single(m.Packages);   // the entry without a folder is dropped
        Assert.Equal(["المجلد مش موجود"], VaultStore.Check(_station, bad, CancellationToken.None));
        Assert.Empty(VaultStore.FindFor(_station, Preloader, new Log(), CancellationToken.None));
        Assert.False(VaultStore.Remove(_station, "x", new Log()).Ok);
        Assert.True(Directory.Exists(Path.GetTempPath()));
    }
}
