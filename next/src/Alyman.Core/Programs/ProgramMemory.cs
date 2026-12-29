using System.Text.Json;
using Alyman.Core.Pc;

namespace Alyman.Core.Programs;

/// <summary>
/// Tools\shop-programs.json at the station: the programs of this Windows, and those of the one before it. The file goes
/// along with the kit and the weekly copy, so after a format ALYMAN knows what the shop had.
/// </summary>
/// <param name="Windows">The installation of Windows <paramref name="Now"/> is about.</param>
/// <param name="Before">What an earlier Windows had and this one does not have yet.</param>
public sealed record ProgramMemory(int Version, string Windows, IReadOnlyList<InstalledApp> Now, IReadOnlyList<InstalledApp> Before)
{
    public const string FileName = "shop-programs.json";
    /// <summary>More than any PC has; a file with more is not ours.</summary>
    private const int Most = 3000;

    public static ProgramMemory Empty { get; } = new(1, string.Empty, [], []);

    private static bool Same(InstalledApp a, InstalledApp b) => Plain(a.Name).Equals(Plain(b.Name), StringComparison.OrdinalIgnoreCase);

    /// <summary>A name without the version in it: "7-Zip 26.06 (x64)" and "7-Zip 25.01 (x64)" are the same program.</summary>
    public static string Plain(string name) =>
        string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !(char.IsAsciiDigit(w.TrimStart('v', 'V', '(').FirstOrDefault()) && w.Contains('.', StringComparison.Ordinal)))).Trim(' ', '-');

    private static List<InstalledApp> Lacking(IEnumerable<InstalledApp> had, IReadOnlyCollection<InstalledApp> now) =>
        had.Where(a => !now.Any(n => Same(n, a))).DistinctBy(a => Plain(a.Name), StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Takes in what is installed now. On another Windows than last time, what that one had is what the shop had; on the
    /// same one, a program that is gone was removed by somebody and is not missed.
    /// </summary>
    public ProgramMemory Learn(string windows, IReadOnlyList<InstalledApp> now)
    {
        ArgumentNullException.ThrowIfNull(now);
        if (windows.Length == 0) return this;
        bool moved = Windows.Length > 0 && !Windows.Equals(windows, StringComparison.OrdinalIgnoreCase);
        var before = Lacking(moved ? Now.Concat(Before) : Before, now);
        return Windows == windows && before.SequenceEqual(Before) && now.SequenceEqual(Now) ? this : new ProgramMemory(1, windows, now, before);
    }

    /// <summary>Adds what a kit says the old PC had: kits from before this file was kept only have their own list.</summary>
    public ProgramMemory Had(IEnumerable<InstalledApp> apps, IReadOnlyCollection<InstalledApp> now)
    {
        var before = Lacking(Before.Concat(apps), now);
        return before.SequenceEqual(Before) ? this : this with { Before = before };
    }

    /// <summary>The technician does not want the rest back.</summary>
    public ProgramMemory Forget() => Before.Count == 0 ? this : this with { Before = [] };

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string Serialize(ProgramMemory memory) => JsonSerializer.Serialize(memory, Indented);

    private static ProgramMemory? Take(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ProgramMemory>(json) is { Windows: not null, Now: { Count: <= Most }, Before: { Count: <= Most } } m
                ? m with { Now = Clean(m.Now), Before = Clean(m.Before) } : null;
        }
        catch (JsonException) { return null; }
    }

    private static List<InstalledApp> Clean(IEnumerable<InstalledApp?> apps) =>
        apps.Where(a => !string.IsNullOrWhiteSpace(a?.Name)).Select(a => new InstalledApp(a!.Name, a.Version ?? string.Empty, a.Publisher ?? string.Empty, a.Site ?? string.Empty)).ToList();

    public static bool IsGood(string json) => Take(json) is not null;

    public static ProgramMemory Parse(string? json) => string.IsNullOrWhiteSpace(json) || json.Length > 4 * 1024 * 1024 ? Empty : Take(json) ?? Empty;
}
