using System.Globalization;
using System.Text.RegularExpressions;
using Alyman.Core.Pc;

namespace Alyman.Core.Programs;

public enum ProgramGroup { Base, Phone, General, Remote }

/// <summary>One installer of a program, pinned: all that comes from Microsoft's list is the version, the address and the fingerprint.</summary>
/// <param name="Package">Its name in Microsoft's list.</param>
/// <param name="Kind">The make of installer the arguments are for (see <see cref="ListedInstaller"/>).</param>
/// <param name="Args">How to run it without a window.</param>
/// <param name="From">The maker's address: a site, or one place of it.</param>
/// <param name="Signer">Who must have signed it; null for a maker who does not sign.</param>
/// <param name="Seen">What Windows' list of installed programs calls it.</param>
/// <param name="Evergreen">The address always gives the newest file, so it may be newer than Microsoft's list: then the maker's signature decides.</param>
/// <param name="Least">An older one that is there does not do: the programs that need it ask for more.</param>
public sealed record ProgramPart(string Package, string Arch, string Kind, string Args, string From, string? Signer, string Seen, bool Evergreen = false, string? Least = null);

/// <summary>A program of the shop.</summary>
/// <param name="Use">What it is for, in the shop's words.</param>
/// <param name="Page">The maker's own page, for the day the button does not work.</param>
/// <param name="Usual">Every shop PC needs it: chosen by itself when it is missing.</param>
/// <param name="Needs">Another program of the catalogue it does not run without.</param>
public sealed record ShopProgram(string Id, string Name, string Use, ProgramGroup Group, string Page, IReadOnlyList<ProgramPart> Parts, bool Usual = false, string? Needs = null);

public enum ProgramState { Missing, Old, Here }

/// <summary>How a program stands on this PC.</summary>
/// <param name="Version">The one that is here; empty when it is missing.</param>
/// <param name="Had">It was on this PC before the format, and is not back yet.</param>
/// <param name="Chosen">The button installs it unless the technician takes it out.</param>
public sealed record ProgramRow(ShopProgram Program, ProgramState State, string Version, bool Had, bool Chosen);

/// <summary>A program the shop had that ALYMAN cannot fetch: a box tool with an account, a bought program.</summary>
public sealed record ByHand(string Name, string Version, string Site, bool ShopTool);

public enum SetupEnd { Done, Restart, Newer, Busy, Refused, Failed }

/// <summary>
/// The programs a phone shop needs on a PC, with where each comes from. Written down by hand and checked, one by one:
/// what is not here is not installed. Tools that come with a box or an account (Chimera, Pandora, TFT…) are not: their
/// names bring up more false sites than true ones, so ALYMAN only says that they were there.
/// </summary>
public static partial class ShopPrograms
{
    private const string Microsoft = "Microsoft Corporation", Ms = "microsoft.com/";
    private const string Inno = "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART", Nullsoft = "/S", Burn = "/install /quiet /norestart", Msi = "/qn /norestart";
    /// <summary>Windows' own part, switched on and not downloaded from a maker.</summary>
    public const string Feature = "feature";
    public const string NetFx3 = "net35";

    private static ProgramPart Vc(string year, string arch, string args, string seen, string kind = "exe", string? least = null) =>
        new("Microsoft.VCRedist." + year + "." + arch, arch, kind, args, Ms, Microsoft, seen, Least: least);

    private static ProgramPart Vc12(string year, string arch) =>
        Vc(year, arch, Burn, @"^Microsoft Visual C\+\+ " + year + @" (Redistributable \(" + arch + @"\)|" + arch + " Minimum Runtime)", "burn");

    private static ProgramPart Vc14(string arch) =>
        // one runtime for all since 2015; a program made with a newer Visual C++ than the runtime ends without a word
        Vc("2015+", arch, Burn, @"^Microsoft Visual C\+\+ (v14|20(1[5-9]|2\d)(-20\d\d)?) (Redistributable \(" + arch + @"\)|" + arch + " Minimum Runtime)", "burn", "14.40");

    private static ProgramPart Net(string major) =>
        new("Microsoft.DotNet.DesktopRuntime." + major, "x64", "burn", Burn, Ms, Microsoft, @"^Microsoft Windows Desktop Runtime (- )?" + major + @"\.\d+\.\d+ \(x64\)");

    public static IReadOnlyList<ShopProgram> All { get; } =
    [
        new("vc2005", "Visual C++ 2005", "لأدوات التفليش القديمة", ProgramGroup.Base, "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist",
            [.. new[] { "x86", "x64" }.Select(a => Vc("2005", a, "/Q /C:\"msiexec /i \"\"vcredist.msi\"\" /quiet /norestart\"", a == "x86" ? @"^Microsoft Visual C\+\+ 2005 Redistributable( \(x86\))?$" : @"^Microsoft Visual C\+\+ 2005 Redistributable \(x64\)"))], Usual: true),
        new("vc2008", "Visual C++ 2008", "لأدوات التفليش القديمة", ProgramGroup.Base, "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist",
            [.. new[] { "x86", "x64" }.Select(a => Vc("2008", a, "/qn /norestart", @"^Microsoft Visual C\+\+ 2008 Redistributable - " + a))], Usual: true),
        new("vc2010", "Visual C++ 2010", "لبرامج الفلاش والبوكسات", ProgramGroup.Base, "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist",
            [.. new[] { "x86", "x64" }.Select(a => Vc("2010", a, "/quiet /norestart", @"^Microsoft Visual C\+\+ 2010\s+" + a + " Redistributable"))], Usual: true),
        new("vc2012", "Visual C++ 2012", "لبرامج الفلاش والبوكسات", ProgramGroup.Base, "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist", [Vc12("2012", "x86"), Vc12("2012", "x64")], Usual: true),
        new("vc2013", "Visual C++ 2013", "لبرامج الفلاش والبوكسات", ProgramGroup.Base, "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist", [Vc12("2013", "x86"), Vc12("2013", "x64")], Usual: true),
        new("vc2015", "Visual C++ 2015 وما بعده", "أغلب البرامج الجديدة ما بتفتح بدونه", ProgramGroup.Base, "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist", [Vc14("x86"), Vc14("x64")], Usual: true),
        new(NetFx3, ".NET Framework 3.5", "أدوات قديمة بتطلبه أول ما تفتح، وبيجي من ويندوز نفسه", ProgramGroup.Base, "https://learn.microsoft.com/dotnet/framework/install/dotnet-35-windows",
            [new(string.Empty, "x64", Feature, string.Empty, Ms, Microsoft, "$^")], Usual: true),
        new("net8", ".NET Desktop 8", "بس إذا برنامج طلبه بالاسم", ProgramGroup.Base, "https://dotnet.microsoft.com/download/dotnet/8.0", [Net("8")]),
        new("net10", ".NET Desktop 10", "بس إذا برنامج طلبه بالاسم", ProgramGroup.Base, "https://dotnet.microsoft.com/download/dotnet/10.0", [Net("10")]),

        new("smartswitch", "Samsung Smart Switch", "نقل بيانات سامسونج، ومعه تعريفه", ProgramGroup.Phone, "https://www.samsung.com/smart-switch/",
            [new("Samsung.SmartSwitch", "x86", "exe", "/S", "samsung.com/", "Samsung Electronics Co., Ltd.", @"^(Samsung )?Smart Switch\b")]),
        new("hisuite", "Huawei HiSuite", "نسخ وتحديث هواوي، ومعه تعريفه", ProgramGroup.Phone, "https://consumer.huawei.com/en/support/hisuite/",
            [new("Huawei.HiSuite", "x86", "nullsoft", Nullsoft, "huawei.com/", "Huawei Technologies Co., Ltd.", @"^(Huawei )?Hi ?Suite\b", Evergreen: true)]),
        new("honorsuite", "HonorSuite", "نسخ وتحديث هونر، ومعه تعريفه", ProgramGroup.Phone, "https://www.honor.com/global/support/honorsuite/",
            [new("Honor.HonorSuite", "x86", "zip/nullsoft", Nullsoft, "hihonor.com/", "Honor Device Co., Ltd.", @"^Honor ?Suite\b", Evergreen: true)], Needs: "vc2015"),
        new("itunes", "iTunes", "آيفون: سوفت وير ونسخ، ومعه تعريف آبل", ProgramGroup.Phone, "https://www.apple.com/itunes/",
            [new("Apple.iTunes", "x64", "exe", "/quiet /norestart", "apple.com/", "Apple Inc.", @"^iTunes$")]),

        new("7zip", "7-Zip", "فك ضغط ملفات السوفت وير", ProgramGroup.General, "https://www.7-zip.org/",
            [new("7zip.7zip", "x64", "exe", Nullsoft, "github.com/ip7z/7zip/releases/download/", null, @"^7-Zip\b")]),
        new("winrar", "WinRAR", "فك ضغط ملفات السوفت وير", ProgramGroup.General, "https://www.rarlab.com/download.htm",
            [new("RARLab.WinRAR", "x64", "exe", "-s1", "rarlab.com/", "win.rar GmbH", @"^WinRAR\b")]),
        new("notepadpp", "Notepad++", "فتح ملفات scatter و xml", ProgramGroup.General, "https://notepad-plus-plus.org/",
            [new("Notepad++.Notepad++", "x64", "nullsoft", Nullsoft, "github.com/notepad-plus-plus/notepad-plus-plus/releases/download/", "NOTEPAD++", @"^Notepad\+\+")]),
        new("everything", "Everything", "بيلاقي أي ملف بلحظة", ProgramGroup.General, "https://www.voidtools.com/",
            [new("voidtools.Everything", "x64", "nullsoft", Nullsoft, "voidtools.com/", "voidtools PTY LTD", @"^Everything\b")]),
        new("chrome", "Google Chrome", "متصفح", ProgramGroup.General, "https://www.google.com/chrome/",
            [new("Google.Chrome", "x64", "wix", Msi, "dl.google.com/", "Google LLC", @"^Google Chrome$", Evergreen: true)]),
        new("firefox", "Mozilla Firefox", "متصفح", ProgramGroup.General, "https://www.mozilla.org/firefox/",
            [new("Mozilla.Firefox", "x64", "nullsoft", "/S /PreventRebootRequired=true", "mozilla.net/", "Mozilla Corporation", @"^Mozilla Firefox\b")]),
        new("telegram", "Telegram", "مجموعات السوفت وير والملفات", ProgramGroup.General, "https://desktop.telegram.org/",
            [new("Telegram.TelegramDesktop", "x64", "inno", Inno, "github.com/telegramdesktop/tdesktop/releases/download/", "Telegram FZ-LLC", @"^Telegram Desktop\b")]),
        new("vlc", "VLC", "تشغيل كل أنواع الفيديو", ProgramGroup.General, "https://www.videolan.org/vlc/",
            [new("VideoLAN.VLC", "x64", "nullsoft", Nullsoft, "videolan.org/", "VideoLAN", @"^VLC media player\b")]),
        new("sumatra", "SumatraPDF", "فتح المخططات وملفات PDF", ProgramGroup.General, "https://www.sumatrapdfreader.org/",
            [new("SumatraPDF.SumatraPDF", "x64", "exe", "-s -allusers -install -with-preview", "sumatrapdfreader.org/", "Krzysztof Kowalczyk", @"^SumatraPDF\b")]),

        new("anydesk", "AnyDesk", "تحكّم عن بعد", ProgramGroup.Remote, "https://anydesk.com/download",
            [new("AnyDesk.AnyDesk", "x86", "exe", "--install \"C:\\Program Files (x86)\\AnyDesk\" --silent --update-auto --create-desktop-icon --create-shortcuts", "anydesk.com/", "AnyDesk Software GmbH", @"^AnyDesk\b", Evergreen: true)]),
        new("teamviewer", "TeamViewer", "تحكّم عن بعد", ProgramGroup.Remote, "https://www.teamviewer.com/download/",
            [new("TeamViewer.TeamViewer", "x64", "nullsoft", Nullsoft, "teamviewer.com/", "TeamViewer Germany GmbH", @"^TeamViewer\b")]),
        new("ultraviewer", "UltraViewer", "تحكّم عن بعد", ProgramGroup.Remote, "https://www.ultraviewer.net/",
            [new("DucFabulous.UltraViewer", "x86", "inno", Inno, "ultraviewer.net/", "DUC FABULOUS CO.,LTD", @"^UltraViewer\b", Evergreen: true)]),
    ];

    public static ShopProgram? Find(string? id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>
    /// What to install for a phone's driver that is missing: the maker's program with what it needs. Empty when there is
    /// none, or when it is here already: then only the driver itself is gone, and installing the program again would do nothing.
    /// </summary>
    public static IReadOnlyList<ShopProgram> Bringing(string program, Func<ShopProgram, ProgramState> state) =>
        Asked(program, state) is { } asked && asked.Any(p => state(p) != ProgramState.Here) ? asked : [];

    /// <summary>The programs a page asks for ("7zip,winrar"), with what they need, in the order they are installed in. Null when one is unknown.</summary>
    public static IReadOnlyList<ShopProgram>? Asked(string? ids, Func<ShopProgram, ProgramState> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var want = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in (ids ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Find(id) is not { } p) return null;
            want.Add(id);
            if (p.Needs is { } need && state(Find(need)!) != ProgramState.Here) want.Add(need);
        }
        return All.Where(p => want.Contains(p.Id)).ToList();
    }

    // ---------- what is here ----------

    private static readonly Dictionary<string, Regex> Names = All.SelectMany(p => p.Parts).Select(p => p.Seen).Distinct()
        .ToDictionary(s => s, s => new Regex(s, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));

    public static InstalledApp? Installed(ProgramPart part, IEnumerable<InstalledApp> apps)
    {
        ArgumentNullException.ThrowIfNull(part);
        return apps.Where(a => Names[part.Seen].IsMatch(a.Name)).OrderByDescending(a => Number(a.Version)).FirstOrDefault();
    }

    /// <summary>"14.52.37029.0" and "7.30.0" as something that can be compared; 0.0 for what is no version.</summary>
    public static Version Number(string? version)
    {
        var parts = (version ?? string.Empty).Trim().Split('.').Take(4).Select(p => new string([.. p.TakeWhile(char.IsAsciiDigit)])).TakeWhile(p => p.Length is > 0 and < 10).Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToList();
        return parts.Count switch { 0 => new Version(0, 0), 1 => new Version(parts[0], 0), 2 => new Version(parts[0], parts[1]), 3 => new Version(parts[0], parts[1], parts[2]), _ => new Version(parts[0], parts[1], parts[2], parts[3]) };
    }

    [GeneratedRegex(@"\d+(\.\d+){2,3}", RegexOptions.CultureInvariant)]
    private static partial Regex LongNumber();
    [GeneratedRegex(@"\d+(\.\d+)+", RegexOptions.CultureInvariant)]
    private static partial Regex AnyNumber();

    /// <summary>The version as people know it: ".NET 10.0.16" calls itself 80.64.63230 when Visual Studio brought it, and AnyDesk "ad 9.8.6".</summary>
    public static string Shown(InstalledApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return LongNumber().Match(app.Name) is { Success: true } n ? n.Value : AnyNumber().Match(app.Version) is { Success: true } v ? v.Value : app.Version;
    }

    public static ProgramState State(ProgramPart part, IEnumerable<InstalledApp> apps)
    {
        ArgumentNullException.ThrowIfNull(part);
        return Installed(part, apps) is not { } a ? ProgramState.Missing : part.Least is { } least && Number(a.Version) < Number(least) ? ProgramState.Old : ProgramState.Here;
    }

    /// <summary>A program of several parts is here when all of them are.</summary>
    /// <param name="netFx3">Whether .NET Framework 3.5 is switched on in Windows.</param>
    public static ProgramState State(ShopProgram program, IReadOnlyCollection<InstalledApp> apps, bool netFx3)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (program.Id == NetFx3) return netFx3 ? ProgramState.Here : ProgramState.Missing;
        return program.Parts.Min(p => State(p, apps));
    }

    /// <summary>Every program of the catalogue as it stands here.</summary>
    /// <param name="before">What this PC had before the format and does not have now.</param>
    public static IReadOnlyList<ProgramRow> Rows(IReadOnlyCollection<InstalledApp> apps, bool netFx3, IReadOnlyCollection<InstalledApp> before)
    {
        ArgumentNullException.ThrowIfNull(before);
        return All.Select(p =>
        {
            var state = State(p, apps, netFx3);
            bool had = state == ProgramState.Missing && p.Id != NetFx3 && p.Parts.Any(x => Installed(x, before) is not null);
            string version = state == ProgramState.Missing ? string.Empty : p.Parts.Select(x => Installed(x, apps)).OfType<InstalledApp>().Select(Shown).MinBy(Number) ?? string.Empty;
            return new ProgramRow(p, state, version, had, state != ProgramState.Here && (p.Usual || had));
        }).ToList();
    }

    [GeneratedRegex(@"^(Microsoft (Visual C\+\+|\.NET|Windows Desktop|ASP\.NET|Edge|Update|OneDrive|GameInput|XNA|Teams|Intune|Search)|Windows |Update for|vs_|Intel|AMD\b|NVIDIA|Realtek|Bonjour|Apple (Software|Mobile|Application)|Python Launcher|WebView2|ALYMAN)|Drivers?\b|Redistributable|Runtime|Maintenance Service|Chipset|Update Helper|\(KB\d+\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BroughtAlong();

    /// <summary>What the shop had and ALYMAN cannot fetch, the shop's tools first. Parts that other programs or Windows bring along are left out.</summary>
    public static IReadOnlyList<ByHand> Others(IEnumerable<InstalledApp> before)
    {
        ArgumentNullException.ThrowIfNull(before);
        return before.Where(a => !BroughtAlong().IsMatch(a.Name) && !Names.Values.Any(n => n.IsMatch(a.Name)))
            .DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(a => new ByHand(a.Name, a.Version, Site(a.Site), a.ShopTool))
            .OrderBy(a => a.ShopTool ? 0 : 1).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The site a program wrote about itself in Windows' own list, as "https://host/…"; empty when it is not one.</summary>
    public static string Site(string? written) =>
        Uri.TryCreate((written ?? string.Empty).Trim(), UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u!.IsDefaultPort && u.UserInfo.Length == 0
        && u.HostNameType == UriHostNameType.Dns && u.IdnHost.Contains('.', StringComparison.Ordinal) && u.AbsoluteUri.Length <= 300 ? "https://" + u.IdnHost + u.PathAndQuery : string.Empty;

    /// <summary>What the first page says after a format; empty when nothing the shop had is missing.</summary>
    public static string Notice(IEnumerable<ProgramRow> rows, IEnumerable<ByHand> others)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(others);
        static string Some(List<string> names) => string.Join("، ", names.Take(4)) + (names.Count > 4 ? " وغيرهن" : string.Empty);
        List<string> back = rows.Where(r => r.Had).Select(r => r.Program.Name).ToList(), hand = others.Where(o => o.ShopTool).Select(o => o.Name).ToList();
        return back.Count > 0 ? "برامج كانت عندك قبل الفورمات وناقصة هلّق: " + Some(back) : hand.Count > 0 ? "أدوات محل كانت عندك قبل الفورمات ولسّا ما رجعت: " + Some(hand) : string.Empty;
    }

    // ---------- how an installer ended ----------

    public static SetupEnd End(int code) => code switch
    {
        0 => SetupEnd.Done,
        3010 or 1641 => SetupEnd.Restart,
        1638 => SetupEnd.Newer,          // another version of it is there already
        1618 => SetupEnd.Busy,           // Windows installs one thing at a time
        1602 or 1223 => SetupEnd.Refused,
        _ => SetupEnd.Failed,
    };
}
