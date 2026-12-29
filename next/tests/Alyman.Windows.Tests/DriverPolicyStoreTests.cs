using System.Diagnostics;
using Alyman.App;
using Alyman.Core.Drivers;
using Alyman.Windows;
using Xunit.Abstractions;

namespace Alyman.Windows.Tests;

/// <summary>The driver policy as this very Windows has it. Only reading: nothing here loads a driver or changes a policy.</summary>
public sealed class DriverPolicyStoreTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _shop = Directory.CreateTempSubdirectory("alyman-policy-").FullName;
    public void Dispose() => Directory.Delete(_shop, recursive: true);

    [Fact]
    public async Task This_Windows_says_how_it_stands_with_the_policy()
    {
        var look = await DriverPolicyStore.LookAsync(CancellationToken.None);
        output.WriteLine($"{DriverPolicyStore.Build()}: {look.Mode}, began {look.Began}, list {look.List.Version} (own {look.List.OfThisWindows}, {look.ListAt}), {DriverPolicyStore.Events().Count} events, {DriverPolicyStore.EvaluationValues()}");
        Assert.Equal(DriverPolicyStore.Build() < DriverPolicy.FirstBuild, look.Mode == PolicyMode.NotHere);
        bool file = File.Exists(Path.Combine(Environment.SystemDirectory, "CodeIntegrity", "CiPolicies", "Active", "{" + DriverPolicy.AuditId + "}.cip"));
        if (file && look.Mode != PolicyMode.NotHere)
        {
            Assert.True(look.List.OfThisWindows);
            Assert.True(look.Mode is PolicyMode.Evaluation or PolicyMode.Enforced, look.Mode.ToString());
        }
    }

    [Fact]
    public async Task Every_driver_of_this_PC_is_judged_and_none_of_Microsofts_is_called_old()
    {
        var clock = Stopwatch.StartNew();
        var r = await DriverPolicyStore.ReportAsync(_shop, CancellationToken.None);
        output.WriteLine($"{r.Drivers.Count} drivers in {clock.ElapsedMilliseconds} ms, {r.Look.Mode}");
        foreach (var d in r.Drivers) output.WriteLine($"  {d.Fate} {d.Published} {d.Provider} {d.Version} [{d.ClassName}] {string.Join(' ', d.Files)} signer '{d.Signer}'{(d.Loose ? " loose" : "")}{(d.Recorded ? " recorded" : "")}");
        Assert.DoesNotContain(r.Drivers, d => d.Risk && !d.Recorded && (d.Provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) || d.Signer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(r.Drivers, d => d.Fate == DriverFate.Unread);                     // each package was found in the driver store
        Assert.Equal(r.Look.Mode != PolicyMode.NotHere, File.Exists(DriverPolicyStore.FilePath(_shop)));
    }

    [Fact]
    public void Windows_own_kernel_files_are_known_as_Microsofts_by_their_signature_or_a_catalog()
    {
        using var catalogs = new InstalledCatalogs();
        int inside = 0, outside = 0;
        var none = new List<string>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Environment.SystemDirectory, "drivers"), "*.sys"))
        {
            if (SignedImage.Read(File.ReadAllBytes(f)) is not { } image) continue;
            if (image.Signatures.Any(s => DriverPolicy.IsMicrosofts(s.Signer))) inside++;
            else if (catalogs.Of(image).Any(s => DriverPolicy.IsMicrosofts(s.Signer))) outside++;
            else none.Add(Path.GetFileName(f) + " " + string.Join(" + ", image.Signatures.Select(s => s.Signer)));
        }
        output.WriteLine($"{inside} by their own signature, {outside} by a catalog, neither: {string.Join(" | ", none)}");
        Assert.True(outside > 0 && inside + outside > 100 && none.Count < 20);
    }

    [Fact]
    public async Task The_watch_waits_for_the_technician_and_then_says_what_it_found()
    {
        if (DriverPolicyStore.Build() < DriverPolicy.FirstBuild) return;
        var pushed = new List<string>();
        bool held = true;
        using var watch = new PolicyWatch(_shop, () => Volatile.Read(ref held), (title, text, _) => output.WriteLine(title + ": " + text), j => { lock (pushed) pushed.Add(j); }, () => { }, TimeSpan.Zero);
        watch.Pass();
        await Task.Delay(300);
        Assert.False(File.Exists(DriverPolicyStore.FilePath(_shop)));
        Volatile.Write(ref held, false);
        watch.Pass();
        for (var c = Stopwatch.StartNew(); c.Elapsed.TotalSeconds < 60; await Task.Delay(100)) lock (pushed) if (pushed.Count > 0) break;
        lock (pushed) Assert.Contains("\"ev\":\"policy\"", Assert.Single(pushed), StringComparison.Ordinal);
        Assert.True(DriverPolicy.IsGood(File.ReadAllText(DriverPolicyStore.FilePath(_shop))));
    }
}
