using System.Text.RegularExpressions;

namespace Alyman.Core.Reports;

/// <summary>
/// Takes what is personal out of a text before it goes into «ابعت تقرير»: the Windows user folder, the PC's name,
/// e-mail addresses, IMEI numbers and phone serials. What helps find a bug (versions, codes, hardware IDs) stays.
/// </summary>
public static partial class ReportScrub
{
    [GeneratedRegex(@"(?i)(\\Users\\)[^\\/:*?""<>|\r\n]+")]
    private static partial Regex UserFolder();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+\.[\w.-]+", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"(?<!\d)\d{15}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Imei();

    /// <summary>A phone's serial at the end of its USB instance ID; Windows' own made-up IDs always carry an '&amp;'.</summary>
    [GeneratedRegex(@"(?i)(USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&MI_[0-9A-F]{2})?\\)([A-Z0-9]{5,40})(?![&\w])")]
    private static partial Regex UsbSerial();

    /// <param name="machine">The PC's name; left alone when shorter than 4 letters or when it is "ALYMAN" itself.</param>
    public static string Clean(string? text, string? machine = null)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        string s = UserFolder().Replace(text, "$1[USER]");
        s = Email().Replace(s, "[EMAIL]");
        s = UsbSerial().Replace(s, "$1[SERIAL]");
        s = Imei().Replace(s, "[IMEI]");
        if (machine is { Length: >= 4 } m && !m.Equals("ALYMAN", StringComparison.OrdinalIgnoreCase))
            s = Regex.Replace(s, @"(?<![\w-])" + Regex.Escape(m) + @"(?![\w-])", "[PC]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return s;
    }
}
