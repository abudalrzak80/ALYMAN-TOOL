using System.Text.RegularExpressions;

namespace Alyman.Core.Devices;

public enum ChipVendor
{
    Other,
    Tensor,
    MediaTek,
    Qualcomm,
    Unisoc,
    Kirin,
    Exynos,
}

/// <summary>Chip vendor from <c>ro.board.platform</c> / <c>ro.hardware</c> and <c>ro.soc.model</c>.</summary>
public static partial class ChipPlatform
{
    // Order matters: Google Tensor first (gs101 / zuma), then the rest.
    [GeneratedRegex(@"gs\d{3}|zuma|tensor", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TensorRx();
    [GeneratedRegex(@"mt\d|mediatek|dimensity|helio", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MtkRx();
    [GeneratedRegex(@"sm\d|msm|sdm|qcom|snapdrag|kona|lahaina|taro|kalama|pineapple|bengal|holi|lito", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QcRx();
    [GeneratedRegex(@"sp\d|ums\d|unisoc|spreadtrum", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpdRx();
    [GeneratedRegex(@"kirin|hi\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KirinRx();
    [GeneratedRegex(@"exynos|universal\d|s5e", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExynosRx();

    public static ChipVendor Detect(string? platform, string? chip)
    {
        string s = (platform ?? string.Empty) + " " + (chip ?? string.Empty);
        if (TensorRx().IsMatch(s)) return ChipVendor.Tensor;
        if (MtkRx().IsMatch(s)) return ChipVendor.MediaTek;
        if (QcRx().IsMatch(s)) return ChipVendor.Qualcomm;
        if (SpdRx().IsMatch(s)) return ChipVendor.Unisoc;
        if (KirinRx().IsMatch(s)) return ChipVendor.Kirin;
        if (ExynosRx().IsMatch(s)) return ChipVendor.Exynos;
        return ChipVendor.Other;
    }
}
