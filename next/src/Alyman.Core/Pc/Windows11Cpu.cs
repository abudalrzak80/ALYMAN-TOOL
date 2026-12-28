using System.Globalization;
using System.Text.RegularExpressions;

namespace Alyman.Core.Pc;

/// <summary>
/// Whether Windows 11 supports a processor, from the name Windows shows for it. Microsoft publishes the supported series
/// (learn.microsoft.com, "Windows 11 supported Intel / AMD processors"): the rules here say the same as those two lists.
/// Null when the name does not settle it: then the technician is sent to the list, never told a guess.
/// </summary>
public static partial class Windows11Cpu
{
    [GeneratedRegex(@"\b[im][3579]-(?<n>\d{3,5})(?<s>[A-Z0-9]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IntelCore();

    /// <summary>Core Ultra, and the "Core 5 120U" of Series 1 and later.</summary>
    [GeneratedRegex(@"\bUltra\b|Core(?:\(TM\)|™)? ?[3579] (?:processor )?\d{3}[A-Z]{0,2}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IntelNew();

    [GeneratedRegex(@"\b(?<k>Celeron|Pentium)\b.*?\b(?<l>[GJN])?(?<n>\d{4})(?<s>[A-Z]*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IntelSmall();

    [GeneratedRegex(@"\b[im][3579]?-\dY\d\d|\bi[3579] CPU +(?:[A-Z] +)?\d{3}|\bCore(?:\(TM\)|™)?2\b|Core(?:\(TM\)|™)? (?:Duo|Solo)\b|\bAtom\b|Pentium(?:\(R\)|®)? (?:4|D|M|III|Dual)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IntelOld();

    [GeneratedRegex(@"\bRyzen\b.*?\b(?<n>\d{3,4})(?<s>[A-Z]*(?:3D)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ryzen();

    [GeneratedRegex(@"\bPhenom\b|\bSempron\b|\bOpteron\b|\bTurion\b|\bAMD FX\b|\bFX(?:\(tm\)|™)?-\d|\bA(?:4|6|8|9|10|12)-\d|\bE[12]?-\d|Athlon(?:\(tm\)|™)? (?:II|64|X[24])\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AmdOld();

    [GeneratedRegex(@"\bAMD 30[12][05]e\b|\bAthlon\b.*?\b(?:3000G|3[02]0GE|300U|3045B|7[12]20[EUC]|3050[A-Z]*|31[25]0[A-Z]*|3125[A-Z]*|4150[A-Z]*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Athlon();

    public static bool? Supported(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        bool amd = name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase);
        return amd ? Amd(name) : name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? Intel(name) : null;
    }

    private static int Num(Match m) => int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);

    private static bool? Intel(string name)
    {
        if (name.Contains("Xeon", StringComparison.OrdinalIgnoreCase)) return null;      // some are, some are not
        if (IntelOld().IsMatch(name)) return false;
        if (IntelCore().Match(name) is { Success: true } core)
        {
            string digits = core.Groups["n"].Value, more = core.Groups["s"].Value.ToUpperInvariant();
            // i5-10400 and i7-1165G7 are the 10th and 11th generation, i5-8400 the 8th, i7-920 the first
            int gen = digits.Length == 3 ? 1 : digits.Length == 4 && digits[0] == '1' ? Num(core) / 100 : Num(core) / 1000;
            if (gen >= 8) return true;
            // of the 7th generation only the X-series and one laptop chip in some PCs are on the list
            return gen == 7 && (more.Contains('X', StringComparison.Ordinal) || digits + more == "7820HQ") ? null : false;
        }
        if (IntelNew().IsMatch(name)) return true;
        if (IntelSmall().Match(name) is not { Success: true } small) return null;
        int n = Num(small);
        string line = small.Groups["l"].Value.ToUpperInvariant();
        bool celeron = small.Groups["k"].Value.StartsWith("C", StringComparison.OrdinalIgnoreCase);
        return line switch
        {
            "G" => celeron ? n >= 4900 : n >= 5400,                 // G3930 and G4560 are the 7th generation
            "J" or "N" => n >= 4000 && !(n is >= 4200 and < 4300),  // N3350 and N4200 are of 2016
            _ => n >= (celeron ? 4000 : 5000) ? true : n < 3000 ? false : null,      // 3867U is one, 3865U is not
        };
    }

    private static bool? Amd(string name)
    {
        if (name.Contains("EPYC", StringComparison.OrdinalIgnoreCase)) return null;
        if (name.Contains("Ryzen AI", StringComparison.OrdinalIgnoreCase)) return true;
        if (Ryzen().Match(name) is { Success: true } r)
        {
            int n = Num(r);
            string more = r.Groups["s"].Value.ToUpperInvariant();
            if (n < 1000) return true;                              // "Ryzen 7 250": the newest names have three digits
            if (n < 2000) return false;
            // of the 2000s only the ones for desktop PCs without graphics are on the list: not 2200G, 2400G, 2500U
            if (n < 3000 && name.Contains("Threadripper", StringComparison.OrdinalIgnoreCase)) return null;
            return n >= 3000 || more is "" or "X" or "E";
        }
        if (AmdOld().IsMatch(name)) return false;
        return Athlon().IsMatch(name) ? true : null;
    }
}
