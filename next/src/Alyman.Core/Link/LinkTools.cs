namespace Alyman.Core.Link;

/// <summary>One thing Claude may ask ALYMAN for.</summary>
/// <param name="Schema">Its arguments, as JSON Schema.</param>
public sealed record LinkTool(string Name, string Title, string Description, bool ReadOnly, string Schema);

/// <summary>
/// Everything the link offers. Four of the five only read. The fifth starts one of ALYMAN's own fixed repairs, by the
/// id ALYMAN itself gave it, after a click on this PC: no command, path or registry key ever comes from outside.
/// </summary>
public static class LinkTools
{
    public const string Check = "alyman_check", Log = "alyman_log", SelfTest = "alyman_selftest", Fix = "alyman_fix", Job = "alyman_job";

    /// <summary>A call waits this long at most, well inside every app's own time limit; what lasts longer is asked for again.</summary>
    public const int MaxWaitSeconds = 25;

    private const string NoArgs = """{"type":"object","properties":{},"additionalProperties":false}""";

    public static IReadOnlyList<LinkTool> All { get; } =
    [
        new(Check, "فحص المشاكل",
            "What is wrong on this PC right now, in one short text: connected phones and their drivers, devices with a Device Manager error, missing drivers, drivers another program replaced, PC freezes, ALYMAN's own recent errors and update state, and the fix ids alyman_fix accepts. Call it first.",
            true, NoArgs),
        new(Fix, "إصلاح",
            "Runs ALYMAN's own repairs by the ids alyman_check listed (e.g. \"devices\", \"modes\", \"repair:mtpfix\"). Only when the user asked for a fix. Put every id in one call: the user approves them with one click in ALYMAN's window on the PC. Returns the result, or that it still waits or runs (then use alyman_job).",
            false, """{"type":"object","properties":{"fixes":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":12,"description":"Fix ids from alyman_check"}},"required":["fixes"],"additionalProperties":false}"""),
        new(Job, "نتيجة الإصلاح",
            "State and last lines of the fix started by alyman_fix. Waits up to 25 seconds for it to end.",
            true, NoArgs),
        new(Log, "السجل",
            "Lines of ALYMAN's log, newest last, when alyman_check is not enough to explain a problem.",
            true, """{"type":"object","properties":{"lines":{"type":"integer","minimum":1,"maximum":200,"description":"How many (default 60)"},"days_ago":{"type":"integer","minimum":0,"maximum":13,"description":"0 = today (default)"},"problems_only":{"type":"boolean","description":"Warnings and errors only"}},"additionalProperties":false}"""),
        new(SelfTest, "فحص ذاتي كامل",
            "ALYMAN tests every part of itself and of this PC (read-only, about 20 seconds). For a fault of the program itself, or a full check-up.",
            true, NoArgs),
    ];

    public static LinkTool? Find(string? name) => All.FirstOrDefault(t => t.Name == name);
}
