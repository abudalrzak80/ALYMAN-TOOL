using Alyman.Core.Drivers;
using Xunit.Abstractions;

namespace Alyman.Windows.Tests;

public class DriverPolicyProbeTests(ITestOutputHelper output)
{
    /// <summary>The policy files of this very Windows can be read to the end; shows their shape and which known names are in them.</summary>
    [Fact]
    public void Every_policy_of_this_Windows_can_be_read()
    {
        string dir = Path.Combine(Environment.SystemDirectory, "CodeIntegrity", "CiPolicies", "Active");
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*.cip"))
        {
            output.WriteLine("== " + Path.GetFileName(f) + " " + new FileInfo(f).Length);
            var p = CodePolicyFile.Read(File.ReadAllBytes(f));
            output.WriteLine($"format {p.Format} options {p.Options:X8} audit {p.Audit} version {p.Version}: {p.Files.Count} files, {p.Signers.Count} signers ({p.Signers.Count(s => s.WellKnown)} well known, {p.Signers.Count(s => s.Publisher.Length > 0)} by publisher, {p.Signers.Count(s => s.Files.Count > 0)} for named files, {p.Signers.Count(s => s.Issuer.Length > 0)} issuer, {p.Signers.Count(s => s.Oem.Length > 0)} oem)");
            foreach (var g in p.Files.GroupBy(x => (x.Kind, Name: x.FileName.Length > 0, Hash: x.Hash.Length, From: x.From > 0, To: x.To is > 0 and < ulong.MaxValue, Internal: x.InternalName.Length > 0)))
                output.WriteLine($"  files {g.Key}: {g.Count()}  e.g. {g.First().FileName} {CodePolicyFile.VersionText(g.First().From)}–{CodePolicyFile.VersionText(g.First().To)}");
            foreach (var s in p.Scenarios)
                output.WriteLine($"  scenario {s.Value}: allowed {s.Allowed.Count} (with exceptions {s.Allowed.Count(a => a.Except.Count > 0)}), denied {s.Denied.Count}, files {s.Files.Count} ({string.Join(' ', s.Files.GroupBy(i => p.Files[i].Kind).Select(g => g.Key + "=" + g.Count()))})");
            foreach (var g in p.Signers.GroupBy(s => (s.WellKnown, Length: s.Root.Length / 2, Publisher: s.Publisher.Length > 0, Files: s.Files.Count > 0, Usages: string.Join('+', s.Usages))))
                output.WriteLine($"  signers {g.Key}: {g.Count()} {(g.Key.WellKnown ? string.Join(' ', g.Select(s => s.Root)) : "")}");
            if (!f.Contains(DriverPolicy.AuditId, StringComparison.OrdinalIgnoreCase)) continue;
            // the list that comes with the program is the forecast on a Windows without the policy: say when Microsoft has a newer one, and what is in it
            var own = DriverAllowList.From(p);
            var shipped = DriverAllowList.Shipped;
            Assert.True(own is { OfThisWindows: true, Certificates: > 300, Files: > 500 }, $"{own.Certificates} certificates, {own.Files} files");
            var now = own.Lines().ToHashSet(StringComparer.Ordinal);
            var then = shipped.Lines().ToHashSet(StringComparer.Ordinal);
            output.WriteLine($"  the list: {own.Version} here, {shipped.Version} in the program; new {now.Except(then).Count()}, gone {then.Except(now).Count()}");
            if (own.Version == shipped.Version) { Assert.Equal(then.Order(), now.Order()); continue; }
            output.WriteLine("  Data/driver-allow.txt can be renewed:");
            foreach (var line in own.Lines()) output.WriteLine(line);
        }
    }
}
