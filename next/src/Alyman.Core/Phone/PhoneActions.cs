namespace Alyman.Core.Phone;

/// <summary>Where a phone can be rebooted to, and the adb/fastboot words for it.</summary>
public sealed record RebootTarget(string Key, string Title, bool Fastboot, IReadOnlyList<string> Args)
{
    public static IReadOnlyList<RebootTarget> All { get; } =
    [
        new("system", "تشغيل عادي", false, ["reboot"]),
        new("recovery", "وضع الريكفري", false, ["reboot", "recovery"]),
        new("bootloader", "وضع البوتلودر / Fastboot", false, ["reboot", "bootloader"]),
        new("download", "وضع التحميل (سامسونج)", false, ["reboot", "download"]),
        new("edl", "وضع EDL 9008 (كوالكوم، إذا كان مسموحاً)", false, ["reboot", "edl"]),
        new("fb-system", "تشغيل عادي", true, ["reboot"]),
        new("fb-bootloader", "إعادة البوتلودر", true, ["reboot-bootloader"]),
        new("fb-recovery", "وضع الريكفري", true, ["reboot", "recovery"]),
    ];

    public static RebootTarget? For(string? key) => All.FirstOrDefault(t => t.Key == key);
}

public static class ShellCommand
{
    public const int MaxLength = 500;

    /// <summary>A shell command typed by the technician: one line, not empty, not too long.</summary>
    public static bool IsValid(string? cmd) =>
        !string.IsNullOrWhiteSpace(cmd) && cmd.Length <= MaxLength && cmd.IndexOfAny(['\r', '\n', '\0']) < 0;
}
