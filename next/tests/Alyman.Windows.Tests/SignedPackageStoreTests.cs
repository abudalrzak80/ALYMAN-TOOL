using Alyman.Core;
using Alyman.Core.Devices;
using Alyman.Core.Drivers;
using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

/// <summary>
/// The real packages from their real sites, given to a real Windows. Only where it is asked for (the «Driver packages»
/// workflow, weekly): a site that is down for an hour must not stop everything else.
/// </summary>
[Collection("the driver store of this Windows")]      // one after the other: each looks at what it added there
public sealed class SignedPackageStoreTests
{
    private sealed class Log : IJobLog { public List<string> Lines { get; } = []; public void Write(LogKind kind, string text) { Lines.Add(kind + ": " + text); Console.WriteLine(text); } }

    private static bool Asked => OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("ALYMAN_REAL_DRIVERS") is { Length: > 0 };

    public static TheoryData<string, int> Sources()
    {
        var all = new TheoryData<string, int>();
        foreach (var p in SignedPackages.All)
            for (int i = 0; i < p.Sources.Count; i++) all.Add(p.Key, i);
        return all;
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task Windows_accepts_the_package_from_every_source(string key, int source)
    {
        if (!Asked) return;
        var package = SignedPackages.All.Single(p => p.Key == key);
        package = package with { Sources = [package.Sources[source]] };
        string root = Directory.CreateTempSubdirectory("alyman-pkg-").FullName;
        var log = new Log();
        try
        {
            var modes = ModeDrivers.All.Where(m => SignedPackages.For([m.HardwareId])?.Key == key).ToList();
            Assert.NotEmpty(modes);
            // the whole way the program goes: download, fingerprint, only the driver files, Microsoft's signature, pnputil
            foreach (var m in modes)
            {
                var got = await SignedPackageStore.StageAsync(root, package, [m.HardwareId], log, CancellationToken.None);
                if (got == WebOutcome.Failed && log.Lines.Any(l => l.Contains(SignedPackageStore.Refuses, StringComparison.Ordinal)))
                {
                    // the site's own choice, and nothing of it was kept: the package must then come from another one (the test below)
                    Console.WriteLine("::warning::" + package.Sources[0].Url.Host + " no longer gives the " + key + " package away");
                    return;
                }
                Assert.True(got == WebOutcome.Fixed, m.Label + "\n" + string.Join('\n', log.Lines));
            }

            string folder = Path.Combine(root, "Drivers", "_Web", package.FolderFor(package.Sources[0]));
            var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList();
            Assert.DoesNotContain(files, f => Path.GetExtension(f).Equals(".exe", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(package.Drivers.Order(), files.Where(f => f.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)).Select(Path.GetFileNameWithoutExtension).Order());
            Assert.Single(log.Lines, l => l.Contains("انحفظ بخزنة اليمان", StringComparison.Ordinal));
            Assert.All(ModeDriverStore.Status().Where(s => modes.Any(m => m.HardwareId == s.HardwareId)), s => Assert.True(s.Ready, s.Label));

            // no internet the second time: the vault has it
            var found = LocalDrivers.Find(root, AutoHeal.Keys([modes[0].HardwareId]), log, CancellationToken.None);
            Assert.Contains(found, f => f.Signature == VaultSignature.Whql);
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    [Theory]
    [InlineData("unisoc")]
    [InlineData("rockchip")]
    public async Task At_least_one_source_still_gives_the_package(string key)
    {
        if (!Asked) return;
        string root = Directory.CreateTempSubdirectory("alyman-pkg-").FullName;
        var log = new Log();
        try
        {
            var (got, folder) = await SignedPackageStore.DownloadAsync(root, SignedPackages.All.Single(p => p.Key == key), log, CancellationToken.None);
            Assert.True(got == WebOutcome.Fixed && folder is not null, string.Join('\n', log.Lines));
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    [Fact]
    public async Task Another_file_at_the_same_address_is_refused()
    {
        if (!Asked) return;
        var good = SignedPackages.Rockchip;
        var changed = good with { Sources = [good.Sources[0] with { Sha256 = new string('0', 64) }] };
        string root = Directory.CreateTempSubdirectory("alyman-pkg-").FullName;
        try
        {
            var log = new Log();
            Assert.Equal(WebOutcome.Failed, await SignedPackageStore.StageAsync(root, changed, [@"USB\VID_2207&PID_350B"], log, CancellationToken.None));
            Assert.Empty(Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task The_catalog_gives_this_windows_its_own_rows_for_a_common_part()
    {
        if (!Asked) return;
        var rows = await CatalogFetcher.RowsAsync(@"PCI\VEN_10EC&DEV_8168", DriverCatalog.MaxBytes, CancellationToken.None);
        Assert.NotEmpty(rows);
        Assert.True(WindowsFit.MinBuild(rows[0].Products) <= CatalogFetcher.Build, rows[0].Products);
    }
}
