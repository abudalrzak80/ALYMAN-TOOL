using System.Text.RegularExpressions;

namespace Alyman.Core.Pc;

public sealed record GpuInfo(string Name, string DriverVersion);

/// <param name="MediaType">HDD, SSD or empty.</param>
/// <param name="Health">Healthy, Warning, Unhealthy or empty.</param>
public sealed record DiskInfo(string Name, string MediaType, long SizeBytes, string Health, int? TemperatureC, int? WearPercent, long? PowerOnHours)
{
    public int SizeGb => (int)Math.Round(SizeBytes / 1_000_000_000.0);
    public bool Healthy => Health.Length == 0 || Health.Equals("Healthy", StringComparison.OrdinalIgnoreCase);
}

public sealed record HardwareInfo(
    string Machine, string Os, string BoardVendor, string BoardModel, string Bios, string Cpu,
    double RamGb, IReadOnlyList<GpuInfo> Gpus, IReadOnlyList<DiskInfo> Disks, bool HasBattery)
{
    /// <summary>Where to get the drivers for this PC, in Arabic (same advice as v10).</summary>
    public IReadOnlyList<string> Advice() => HardwareAdvice.For(this);
}

public static partial class HardwareAdvice
{
    [GeneratedRegex(@"RX [45]\d\d(?!\d)|Polaris|Vega", RegexOptions.CultureInvariant)]
    private static partial Regex AmdOld();
    [GeneratedRegex(@"RX [5-9]\d\d\d", RegexOptions.CultureInvariant)]
    private static partial Regex AmdNew();
    /// <summary>Older than Polaris: AMD makes no new drivers for them.</summary>
    [GeneratedRegex(@"\bR[579] M?[23]\d\d(?!\d)|\bR9 (?:Fury|Nano)|\bHD [5-8]\d\d\d", RegexOptions.CultureInvariant)]
    private static partial Regex AmdEnded();
    [GeneratedRegex(@"GeForce|NVIDIA|RTX|GTX", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Nvidia();

    public static IReadOnlyList<string> For(HardwareInfo p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var a = new List<string>();
        string model = p.BoardModel.EndsWith("-CF", StringComparison.OrdinalIgnoreCase) ? p.BoardModel[..^3] : p.BoardModel;
        string v = p.BoardVendor;
        string site = Has(v, "Gigabyte") ? "gigabyte.com" : Has(v, "ASUS") ? "asus.com" : Has(v, "MSI") || Has(v, "Micro-Star") ? "msi.com"
                    : Has(v, "ASRock") ? "asrock.com" : Has(v, "Dell") ? "dell.com/support" : Has(v, "HP") || Has(v, "Hewlett") ? "support.hp.com"
                    : Has(v, "LENOVO") ? "pcsupport.lenovo.com" : string.Empty;
        if (model.Length > 0 || v.Length > 0)
            a.Add(site.Length > 0 ? $"اللوحة الأم: {site} ← ابحث عن {model}" : $"اللوحة الأم: موقع الشركة {v} ← {model}");
        if (Regex.IsMatch(p.Cpu, "Ryzen|Athlon|AMD", RegexOptions.CultureInvariant)) a.Add("الشيبست: amd.com ← Chipset drivers حسب السوكيت");
        else if (p.Cpu.Contains("Intel", StringComparison.OrdinalIgnoreCase)) a.Add("الشيبست: intel.com ← Chipset Device Software");
        foreach (var g in p.Gpus)
        {
            if (AmdOld().IsMatch(g.Name)) a.Add($"كرت الشاشة {g.Name}: من فئة Polaris/Vega، استعمل فرع Adrenalin الخاص بها فقط");
            else if (AmdNew().IsMatch(g.Name)) a.Add($"كرت الشاشة {g.Name}: فرع Adrenalin الحالي من amd.com");
            else if (AmdEnded().IsMatch(g.Name)) a.Add($"كرت الشاشة {g.Name}: قديم، و AMD وقّفت تحديثاته. آخر تعريف إله بصفحة الكرت نفسه على amd.com");
            else if (Nvidia().IsMatch(g.Name)) a.Add($"كرت الشاشة {g.Name}: تعريف nvidia.com");
        }
        if (p.Bios.Length > 0) a.Add($"البيوس {p.Bios}: لا تحدّثه بدون سبب واضح");
        return a;
    }

    private static bool Has(string s, string what) => s.Contains(what, StringComparison.OrdinalIgnoreCase);
}
