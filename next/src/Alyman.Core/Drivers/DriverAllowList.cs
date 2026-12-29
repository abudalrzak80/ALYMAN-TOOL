namespace Alyman.Core.Drivers;

public enum ListAnswer
{
    No,
    /// <summary>The certificate is on it, but only for some files or publishers: not certain for this one.</summary>
    Perhaps,
    Yes,
}

/// <summary>
/// The older drivers Windows goes on accepting after its driver policy of 2026: Microsoft names them by the fingerprint
/// of a signing certificate or of the file itself. Read from the policy of this very Windows when it has one; otherwise
/// the list that came with the program (Data\driver-allow.txt) serves as a forecast.
/// </summary>
public sealed class DriverAllowList
{
    private readonly HashSet<string> _certificates = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _narrowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<DriverAllowList> Own = new(() =>
    {
        using var s = typeof(DriverAllowList).Assembly.GetManifestResourceStream("Alyman.driver.allow") ?? throw new InvalidOperationException("missing resource");
        using var r = new StreamReader(s);
        return Parse(r.ReadToEnd());
    });

    private DriverAllowList(string version, bool ofThisWindows) { Version = version; OfThisWindows = ofThisWindows; }

    public string Version { get; }
    /// <summary>The day it was read (yyyy-MM-dd), for the list that came with the program.</summary>
    public string Day { get; private init; } = string.Empty;
    /// <summary>Read from the policy file of the Windows it is asked about, so its answer is Windows' own.</summary>
    public bool OfThisWindows { get; }
    public int Certificates => _certificates.Count + _narrowed.Count;
    public int Files => _files.Count;

    /// <summary>The list that came with the program.</summary>
    public static DriverAllowList Shipped => Own.Value;

    public static DriverAllowList Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string version = string.Empty, day = string.Empty;
        var lines = text.Split('\n').Select(l => l.Trim().Split(' ', 2)).Where(p => p.Length == 2).ToList();
        foreach (var p in lines)
        {
            if (p[0] == "version") version = p[1];
            else if (p[0] == "read") day = p[1];
        }
        var list = new DriverAllowList(version, false) { Day = day };
        foreach (var p in lines)
        {
            if (p[0] == "C") list._certificates.Add(p[1]);
            else if (p[0] == "F") list._files.Add(p[1]);
        }
        return list;
    }

    /// <summary>What a policy file accepts in the kernel, besides Microsoft's own signatures.</summary>
    public static DriverAllowList From(CodePolicyFile policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var list = new DriverAllowList(policy.Version, true);
        foreach (var scenario in policy.Scenarios.Where(s => s.Value == CodePolicyFile.Kernel))
        {
            var refused = scenario.Denied.Select(d => d.Signer).ToHashSet();
            foreach (var use in scenario.Allowed.Where(u => !refused.Contains(u.Signer)))
            {
                var s = policy.Signers[use.Signer];
                if (s.WellKnown) continue;
                bool any = use.Except.Count == 0 && s.Files.Count == 0 && s.Usages.Count == 0 && s.Publisher.Length + s.Issuer.Length + s.Oem.Length == 0;
                (any ? list._certificates : list._narrowed).Add(s.Root);
            }
            foreach (int i in scenario.Files)
                if (policy.Files[i] is { Kind: PolicyFileKind.Allow, Hash.Length: > 0 } f) list._files.Add(f.Hash);
        }
        return list;
    }

    /// <param name="chain">Fingerprints of the certificates that signed it (<see cref="CodeSignature.Chain"/>).</param>
    /// <param name="hashes">Fingerprints of the file.</param>
    public ListAnswer Accepts(IEnumerable<string> chain, IEnumerable<string> hashes)
    {
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(hashes);
        if (hashes.Any(_files.Contains)) return ListAnswer.Yes;
        var certificates = chain as IReadOnlyCollection<string> ?? chain.ToList();
        return certificates.Any(_certificates.Contains) ? ListAnswer.Yes : certificates.Any(_narrowed.Contains) ? ListAnswer.Perhaps : ListAnswer.No;
    }

    /// <summary>The same entries as text, in the form <see cref="Parse"/> reads (to renew the list that comes with the program).</summary>
    public IEnumerable<string> Lines() => _certificates.Order(StringComparer.Ordinal).Select(c => "C " + c).Concat(_files.Order(StringComparer.Ordinal).Select(f => "F " + f));
}
