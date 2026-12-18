using System.Management;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>Defender's state on this PC.</summary>
public sealed record DefenderStatus(bool Available, bool AntivirusOn, bool RealTimeOn, bool TamperProtected, DateTime? SignaturesUpdated, DateTime? FullScanEnded = null);

/// <summary>
/// Reads Microsoft Defender through its own WMI provider (root\Microsoft\Windows\Defender, the one Get-MpThreat uses):
/// the detections, the state, the exclusions. And lists remote-control programs installed as services. Read-only:
/// nothing is restored, allowed, removed or changed. Needs the administrator rights the program already runs with.
/// </summary>
public static class DefenderReader
{
    private const string Ns = @"root\Microsoft\Windows\Defender";
    public const int Days = 90;

    private static ManagementObjectCollection Query(string ns, string wql)
    {
        var scope = new ManagementScope(ns);
        using var q = new ManagementObjectSearcher(scope, new ObjectQuery(wql));
        return q.Get();
    }

    private static DateTime? When(object? cim)
    {
        try { return cim is string s && s.Length > 0 ? ManagementDateTimeConverter.ToDateTime(s) : cim is DateTime d ? d : null; }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static int Int(object? v) => v switch { byte b => b, ushort u => u, uint u => (int)u, int i => i, sbyte s => s, short s => s, _ => 0 };

    public static DefenderStatus Status()
    {
        try
        {
            using var all = Query(Ns, "SELECT AntivirusEnabled, RealTimeProtectionEnabled, IsTamperProtected, AntivirusSignatureLastUpdated, FullScanEndTime FROM MSFT_MpComputerStatus");
            foreach (ManagementBaseObject o in all)
            {
                using (o)
                    return new DefenderStatus(true, o["AntivirusEnabled"] is true, o["RealTimeProtectionEnabled"] is true,
                        o["IsTamperProtected"] is true, When(o["AntivirusSignatureLastUpdated"]), When(o["FullScanEndTime"]));
            }
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        return new DefenderStatus(false, false, false, false, null);
    }

    /// <summary>The detections of the last <see cref="Days"/> days, newest first, with their names and files.</summary>
    public static IReadOnlyList<Detection> Detections()
    {
        var list = new List<Detection>();
        try
        {
            // the threat catalogue: name and severity by ThreatID
            var names = new Dictionary<long, (string Name, int Severity, bool Active)>();
            using (var threats = Query(Ns, "SELECT ThreatID, ThreatName, SeverityID, IsActive FROM MSFT_MpThreat"))
                foreach (ManagementBaseObject t in threats)
                    using (t)
                        if (t["ThreatID"] is { } id)
                            names[Convert.ToInt64(id, System.Globalization.CultureInfo.InvariantCulture)] = ((string?)t["ThreatName"] ?? string.Empty, Int(t["SeverityID"]), t["IsActive"] is true);

            using var detections = Query(Ns, "SELECT ThreatID, ThreatStatusID, InitialDetectionTime, Resources FROM MSFT_MpThreatDetection");
            var since = DateTime.Now.AddDays(-Days);
            foreach (ManagementBaseObject d in detections)
            {
                using (d)
                {
                    long id = d["ThreatID"] is { } x ? Convert.ToInt64(x, System.Globalization.CultureInfo.InvariantCulture) : 0;
                    var at = When(d["InitialDetectionTime"]);
                    if (at is { } t && t < since) continue;
                    var (name, sev, active) = names.TryGetValue(id, out var n) ? n : ("ThreatID " + id, 0, false);
                    var files = (d["Resources"] as string[] ?? []).Select(SecurityReview.ResourcePath).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
                    // checked on disk now, whatever the history says: "quarantine failed" may mean the file is still there
                    var present = files.Where(StillOnDisk).ToList();
                    int status = Int(d["ThreatStatusID"]);
                    list.Add(new Detection(name, sev, SecurityReview.StatusWords(status), at, files, active, present, status, id));
                }
            }
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidCastException or FormatException or OverflowException)
        {
            AppLog.Warn("Defender: " + e.Message);
        }
        return list.OrderByDescending(x => x.At ?? DateTime.MinValue).ToList();
    }

    private static bool StillOnDisk(string path)
    {
        // only plain file paths ("C:\…"); registry keys and processes are not files
        if (path.Length < 4 || path[1] != ':' || path[2] != '\\') return false;
        try { return File.Exists(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>Real malware still on this PC (see SecurityReview.ActiveInfections). Empty when Defender cannot be read.</summary>
    public static IReadOnlyList<ThreatSummary> ActiveInfections() => SecurityReview.ActiveInfections(Detections(), Status().FullScanEnded);

    /// <summary>Defender's exclusions (paths, processes, extensions), each checked for being too wide.</summary>
    public static IReadOnlyList<ExclusionCheck> Exclusions()
    {
        var list = new List<ExclusionCheck>();
        try
        {
            using var prefs = Query(Ns, "SELECT ExclusionPath, ExclusionProcess, ExclusionExtension FROM MSFT_MpPreference");
            foreach (ManagementBaseObject p in prefs)
            {
                using (p)
                {
                    foreach (var (prop, kind) in new[] { ("ExclusionPath", "path"), ("ExclusionProcess", "process"), ("ExclusionExtension", "extension") })
                        foreach (var v in p[prop] as string[] ?? [])
                            // Windows answers "N/A: Must be an administrator to view exclusions" without the rights
                            if (!string.IsNullOrWhiteSpace(v) && !v.StartsWith("N/A", StringComparison.OrdinalIgnoreCase)) list.Add(SecurityReview.CheckExclusion(v, kind));
                }
            }
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        return list.OrderByDescending(x => x.Risky).ToList();
    }

    /// <summary>Remote-control programs installed as Windows services, whether they run and start with Windows.</summary>
    public static IReadOnlyList<RemoteProgram> RemotePrograms()
    {
        var list = new List<RemoteProgram>();
        try
        {
            using var services = Query(@"root\cimv2", "SELECT Name, DisplayName, State, StartMode FROM Win32_Service");
            foreach (ManagementBaseObject s in services)
            {
                using (s)
                {
                    string name = s["Name"] as string ?? string.Empty, display = s["DisplayName"] as string ?? string.Empty;
                    if (SecurityReview.RemoteProduct(name, display) is not { } product) continue;
                    list.Add(new RemoteProgram(product, display.Length > 0 ? display : name,
                        string.Equals(s["State"] as string, "Running", StringComparison.OrdinalIgnoreCase),
                        string.Equals(s["StartMode"] as string, "Auto", StringComparison.OrdinalIgnoreCase)));
                }
            }
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        return list.OrderByDescending(r => r.Running).ThenBy(r => r.Product, StringComparer.Ordinal).ToList();
    }
}
