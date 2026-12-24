using System.Management;

namespace Alyman.Windows;

/// <summary>
/// For the self-test only: the device list ALYMAN reads straight from the Plug and Play manager, compared with what
/// WMI (Device Manager's own words) says about the same PC. They must name the same devices with the same problems.
/// </summary>
public static class DeviceListCheck
{
    /// <returns>How many devices were compared, and the differences (at most ten, empty when they agree).</returns>
    public static (int Devices, IReadOnlyList<string> Differences) Compare()
    {
        IReadOnlyList<string> last = [];
        int count = 0;
        // a device may come or go between the two readings: only a difference that stays is one
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var wmi = new Dictionary<string, (string Name, int Code)>(StringComparer.OrdinalIgnoreCase);
            using (var q = new ManagementObjectSearcher("SELECT DeviceID, Name, ConfigManagerErrorCode, Present FROM Win32_PnPEntity"))
            using (var all = q.Get())
                foreach (ManagementBaseObject o in all)
                    using (o)
                        if (o["DeviceID"] is string id && o["Present"] is not false)
                            wmi[id] = ((o["Name"] as string ?? string.Empty).Trim(), o["ConfigManagerErrorCode"] is uint u ? (int)u : 0);

            var own = new Dictionary<string, DeviceProps.NameAndCode>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in DeviceProps.PresentIds())
                if (DeviceProps.Look(id) is { } d) own[id] = d;

            var diff = new List<string>();
            foreach (var (id, w) in wmi)
            {
                if (!own.TryGetValue(id, out var o)) diff.Add("ناقص: " + id);
                else if (o.Code != w.Code) diff.Add("رمز " + o.Code + " بدل " + w.Code + ": " + id);
                else if (w.Name.Length > 0 && !o.Name.Equals(w.Name, StringComparison.Ordinal)) diff.Add("اسم «" + o.Name + "» بدل «" + w.Name + "»: " + id);
            }
            diff.AddRange(own.Keys.Where(id => !wmi.ContainsKey(id)).Select(id => "زايد: " + id));
            last = diff.Take(10).ToList();
            count = own.Count;
            if (diff.Count == 0) break;
            Thread.Sleep(1500);
        }
        return (count, last);
    }
}
