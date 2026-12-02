using System.ServiceProcess;
using Alyman.Core.Drivers;
using Microsoft.Win32;

namespace Alyman.Windows;

/// <summary>Reads what the driver-health check needs from this PC. Read-only: changes nothing.</summary>
public static class DriverStore
{
    private const string WpdClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{EEC5AD98-8080-425F-922A-DABF3DE3F69A}";

    public static async Task<DriverStoreSnapshot> ReadAsync(CancellationToken ct = default)
    {
        string pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        var r = await ProcessRunner.RunAsync(pnputil, ["/enum-drivers"], TimeSpan.FromMinutes(2), ProcessRunner.Oem, ct).ConfigureAwait(false);
        var packages = PnpUtil.ParseEnumDrivers(r.Lines);

        var services = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in ServiceController.GetServices().Concat(ServiceController.GetDevices()))
        {
            using (s)
            {
                try { services[s.ServiceName] = s.Status.ToString(); }
                catch (InvalidOperationException) { services[s.ServiceName] = "Unknown"; }
            }
        }

        string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        bool mtpInf = File.Exists(Path.Combine(windir, "INF", "wpdmtp.inf"));

        var filters = new List<string>();
        using (var k = Registry.LocalMachine.OpenSubKey(WpdClassKey))
        {
            foreach (var name in new[] { "UpperFilters", "LowerFilters" })
            {
                switch (k?.GetValue(name))
                {
                    case string[] many: filters.AddRange(many.Where(x => !string.IsNullOrWhiteSpace(x))); break;
                    case string one when one.Trim().Length > 0: filters.Add(one); break;
                }
            }
        }
        return new DriverStoreSnapshot(packages, services, mtpInf, filters);
    }
}
