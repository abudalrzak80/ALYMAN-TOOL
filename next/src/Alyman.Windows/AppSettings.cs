using System.Text.Json;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>The few choices ALYMAN itself needs without its page: settings.json at the station.</summary>
/// <param name="AutoHeal">«تعريف تلقائي»; null until it was ever chosen (then it is on).</param>
/// <param name="PreparedAt">When the phone modes were last looked over by themselves (UTC).</param>
/// <param name="PreparedModes">How many modes this program knew then.</param>
/// <param name="ClaudeLink">«الربط مع Claude»; off until it is switched on.</param>
/// <param name="ClaudeSeen">When Claude's side last came through the link (UTC, to the day); null until it ever did.</param>
/// <param name="Weekly">«نسخة المحل الأسبوعية»: the disk that was chosen for it and how the last copy went; null until one was chosen.</param>
/// <param name="All">How the last «عرّف كل شي» went; null until it was ever pressed.</param>
public sealed record AppSettings(bool? AutoHeal = null, DateTime? PreparedAt = null, bool? ClaudeLink = null, DateTime? ClaudeSeen = null, int? PreparedModes = null,
    BackupChoice? Weekly = null, AllResult? All = null)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly ShopFile<AppSettings> Kept = new("الإعدادات", s => Path.Combine(s, "settings.json"), json => Parse(json) is not null,
        json => Parse(json) ?? new AppSettings(), x => JsonSerializer.Serialize(x, Json));

    private static AppSettings? Parse(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<AppSettings>(json, Json); }
        catch (JsonException) { return null; }
    }

    public static AppSettings Read(string stationRoot) => Kept.Read(stationRoot);

    /// <summary>Applies a change and saves it. Never throws on a disk problem (logged): the choice then holds for this run only.</summary>
    public static AppSettings Change(string stationRoot, Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        try { return Kept.Change(stationRoot, change); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("الإعدادات: " + e.Message); return change(Read(stationRoot)); }
    }
}
