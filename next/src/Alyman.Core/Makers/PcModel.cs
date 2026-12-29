using System.Text.RegularExpressions;

namespace Alyman.Core.Makers;

/// <summary>The PC makers that publish a list of every model's drivers, open to all.</summary>
public enum PcMaker { None, Dell, Hp, Lenovo, Asus }

/// <summary>This PC as its maker knows it.</summary>
/// <param name="Code">Dell: the system ID ("0810"); HP: the board ("8723"); Lenovo: the machine type ("20L5"); ASUS: the board, as its addresses write it ("X515EA", "PRIME-B450M-A"). Empty when only the name is known.</param>
public sealed record PcModel(PcMaker Maker, string Code, string Name)
{
    public static readonly PcModel Unknown = new(PcMaker.None, string.Empty, string.Empty);
    public string MakerName => PcModels.NameOf(Maker);
}

public static partial class PcModels
{
    [GeneratedRegex(@"^[0-9A-F]{4}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Hex();

    [GeneratedRegex(@"(?:^|_)MT_([0-9A-Z]{4})(?:_|$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MachineType();

    [GeneratedRegex(@"^(?=[0-9A-Z]*\d)([0-9A-Z]{4})(?:[0-9A-Z]{0,6})$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LenovoProduct();

    public static string NameOf(PcMaker maker) => maker switch { PcMaker.Dell => "Dell", PcMaker.Hp => "HP", PcMaker.Lenovo => "Lenovo", PcMaker.Asus => "ASUS", _ => string.Empty };

    /// <summary>Reads the model from what the BIOS says (as Windows keeps it). A PC built from parts is known by its board when ASUS made that; one of another maker is <see cref="PcModel.Unknown"/>.</summary>
    /// <param name="sku">SystemSKU.</param>
    /// <param name="board">BaseBoardProduct.</param>
    /// <param name="boardMaker">BaseBoardManufacturer.</param>
    public static PcModel Read(string? manufacturer, string? product, string? sku, string? board, string? boardMaker = null)
    {
        string maker = (manufacturer ?? string.Empty).Trim(), name = (product ?? string.Empty).Trim(), s = (sku ?? string.Empty).Trim(), b = (board ?? string.Empty).Trim();
        bool Is(string word) => maker.StartsWith(word, StringComparison.OrdinalIgnoreCase);
        if (Is("Dell") || Is("Alienware")) return new PcModel(PcMaker.Dell, Hex().IsMatch(s) ? s.ToUpperInvariant() : string.Empty, name);
        if (Is("HP") || Is("Hewlett")) return Hex().IsMatch(b) ? new PcModel(PcMaker.Hp, b.ToUpperInvariant(), name) : PcModel.Unknown;
        if (Is("Lenovo"))
        {
            string type = MachineType().Match(s) is { Success: true } m ? m.Groups[1].Value : LenovoProduct().Match(name) is { Success: true } p ? p.Groups[1].Value : string.Empty;
            return type.Length > 0 ? new PcModel(PcMaker.Lenovo, type.ToUpperInvariant(), name) : PcModel.Unknown;
        }
        // HP and others had boards made by ASUS too: the board counts only when nobody else put his name on the PC
        if (Is("ASUS") || AsusCatalog.IsFiller(maker) && (boardMaker ?? string.Empty).Trim().StartsWith("ASUS", StringComparison.OrdinalIgnoreCase))
        {
            string code = AsusCatalog.Slug(b) is { Length: > 0 } slug ? slug : AsusCatalog.InName(name).FirstOrDefault() ?? string.Empty;
            return code.Length > 0 ? new PcModel(PcMaker.Asus, code, AsusCatalog.IsFiller(name) ? b : name) : PcModel.Unknown;
        }
        return PcModel.Unknown;
    }
}
