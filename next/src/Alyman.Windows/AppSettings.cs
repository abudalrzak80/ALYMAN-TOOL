using System.Text;
using System.Text.Json;

namespace Alyman.Windows;

/// <summary>The few choices ALYMAN itself needs without its page: settings.json at the station.</summary>
/// <param name="AutoHeal">«تعريف تلقائي»; null until it was ever chosen (then it is on).</param>
/// <param name="PreparedAt">When the phone modes were last looked over by themselves (UTC).</param>
/// <param name="ClaudeLink">«الربط مع Claude»; off until it is switched on.</param>
/// <param name="ClaudeSeen">When Claude's side last came through the link (UTC, to the day); null until it ever did.</param>
public sealed record AppSettings(bool? AutoHeal = null, DateTime? PreparedAt = null, bool? ClaudeLink = null, DateTime? ClaudeSeen = null)
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static string FilePath(string stationRoot) => Path.Combine(stationRoot, "settings.json");

    public static AppSettings Read(string stationRoot)
    {
        try
        {
            string p = FilePath(stationRoot);
            return File.Exists(p) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(p, Encoding.UTF8), Json) ?? new AppSettings() : new AppSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new AppSettings(); }
    }

    public static AppSettings Change(string stationRoot, Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (Gate)
        {
            var after = change(Read(stationRoot));
            try
            {
                string p = FilePath(stationRoot);
                File.WriteAllText(p + ".tmp", JsonSerializer.Serialize(after, Json), new UTF8Encoding(false));
                File.Move(p + ".tmp", p, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn("الإعدادات: " + e.Message); }
            return after;
        }
    }
}
