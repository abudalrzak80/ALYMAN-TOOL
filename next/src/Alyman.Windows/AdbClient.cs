using System.Text.RegularExpressions;
using Alyman.Core.Phone;

namespace Alyman.Windows;

/// <summary>
/// adb and fastboot. Every call names the phone with <c>-s serial</c>, so several phones
/// on one PC never mix ("more than one device" cannot happen).
/// </summary>
public sealed partial class AdbClient
{
    [GeneratedRegex(@"(?m)^Version (\d+)\.", RegexOptions.CultureInvariant)]
    private static partial Regex VersionLine();

    private static readonly TimeSpan Short = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(45);

    public string? AdbPath { get; }
    public string? FastbootPath { get; }

    private AdbClient(string? adb, string? fastboot) { AdbPath = adb; FastbootPath = fastboot; }

    /// <summary>
    /// Finds the NEWEST adb on the PC (an old one on PATH, e.g. C:\Windows\adb.exe 1.0.x,
    /// cannot pair or read new phones) and the fastboot next to it.
    /// </summary>
    public static async Task<AdbClient> LocateAsync(string stationRoot, CancellationToken ct = default)
    {
        var cands = new List<string>();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        cands.Add(Path.Combine(stationRoot, "Tools", "platform-tools", "adb.exe"));
        cands.Add(Path.Combine(stationRoot, "Portable", "platform-tools", "adb.exe"));
        cands.Add(@"C:\platform-tools\adb.exe");
        cands.Add(Path.Combine(local, "Android", "Sdk", "platform-tools", "adb.exe"));
        foreach (var pkgRoot in new[] { Path.Combine(local, "Microsoft", "WinGet", "Packages"), Path.Combine(pf, "WinGet", "Packages") })
        {
            if (!Directory.Exists(pkgRoot)) continue;
            foreach (var d in Directory.EnumerateDirectories(pkgRoot, "Google.PlatformTools*"))
                cands.Add(Path.Combine(d, "platform-tools", "adb.exe"));
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { cands.Add(Path.Combine(dir.Trim('"'), "adb.exe")); } catch (ArgumentException) { }
        }

        string? best = null; int bestMajor = -1;
        foreach (var c in cands.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(c)) continue;
            var r = await ProcessRunner.RunAsync(c, ["version"], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            var m = VersionLine().Match(string.Join("\n", r.Lines));
            int major = m.Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            if (major > bestMajor) { best = c; bestMajor = major; }
        }
        string? fb = best is null ? null : Path.Combine(Path.GetDirectoryName(best)!, "fastboot.exe");
        return new AdbClient(best, fb is not null && File.Exists(fb) ? fb : null);
    }

    private async Task<ProcessResult> Adb(TimeSpan t, CancellationToken ct, params string[] args)
    {
        if ((RunningAdb(AdbPath) ?? AdbPath) is not { } adb) return ProcessResult.NotStarted("adb not found");
        using var _ = AdbServer.Use(adb);
        return await ProcessRunner.RunAsync(adb, args, t, ct).ConfigureAwait(false);
    }

    private static string? _toldAdb;

    /// <summary>
    /// The adb.exe whose server is running now, often another flashing tool's own (TFT, Chimera, UnlockTool ship their
    /// own adb). Talking through that same adb keeps its server: an adb of another version would kill it ("server
    /// version doesn't match this client") and cut that tool off from the phone. Null when no adb server runs.
    /// </summary>
    /// <param name="own">ALYMAN's own adb: when that is the one running, there is nothing to tell.</param>
    private static string? RunningAdb(string? own)
    {
        string? found = null;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("adb"))
        {
            using (p)
            {
                if (found is not null) continue;
                try { if (p.MainModule?.FileName is { } f && File.Exists(f)) found = f; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        }
        if (found is not null && !string.Equals(found, own, StringComparison.OrdinalIgnoreCase) && !string.Equals(found, _toldAdb, StringComparison.OrdinalIgnoreCase))
        {
            _toldAdb = found;
            AppLog.Info("adb: في سيرفر adb شغّال، رح استعمله هو نفسه حتى ما يتسكّر على الأداة يلي شغّلته: " + found);
        }
        return found;
    }

    private Task<ProcessResult> Shell(string serial, TimeSpan t, CancellationToken ct, params string[] cmd)
        => Adb(t, ct, ["-s", serial, "shell", .. cmd]);

    public async Task<IReadOnlyList<AdbDevice>> DevicesAsync(CancellationToken ct = default)
        => AdbParse.Devices((await Adb(Short, ct, "devices", "-l").ConfigureAwait(false)).Lines);

    /// <summary>Reads the full device card of one phone.</summary>
    public async Task<PhoneCard> ReadCardAsync(string serial, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serial);
        var props = AdbParse.Getprop((await Shell(serial, Long, ct, "getprop").ConfigureAwait(false)).Lines);

        string imei = Imei.FromProps(props);
        foreach (var tx in new[] { "1", "3", "4" })
        {
            if (imei.Length > 0) break;
            imei = AdbParse.ImeiFromServiceCall((await Shell(serial, Short, ct, "service", "call", "iphonesubinfo", tx).ConfigureAwait(false)).Lines);
        }
        var battery = PhoneCard.ParseBattery((await Shell(serial, Short, ct, "dumpsys", "battery").ConfigureAwait(false)).Lines);
        // "su -c id" answers uid=0 only on a rooted phone; without su it just fails
        var su = await Shell(serial, TimeSpan.FromSeconds(12), ct, "su", "-c", "id").ConfigureAwait(false);
        bool rooted = su.Lines.Any(l => l.Contains("uid=0", StringComparison.Ordinal));
        return PhoneCard.FromProps(serial, props, imei, rooted, battery);
    }

    /// <summary>Takes a screenshot on the phone and copies it to <paramref name="folder"/>. Returns the PNG path, or null.</summary>
    public async Task<string?> ScreenshotAsync(string serial, string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serial);
        Directory.CreateDirectory(folder);
        const string onPhone = "/sdcard/alyman_shot.png";
        var cap = await Shell(serial, Long, ct, "screencap", "-p", onPhone).ConfigureAwait(false);
        if (!cap.Ok) return null;
        string name = "Screen_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture) + ".png";
        string local = Path.Combine(folder, name);
        await Adb(Long, ct, "-s", serial, "pull", onPhone, local).ConfigureAwait(false);
        await Shell(serial, Short, ct, "rm", "-f", onPhone).ConfigureAwait(false);
        return File.Exists(local) && new FileInfo(local).Length > 0 ? local : null;
    }

    /// <summary>adb or fastboot with fixed, validated words (reboot targets).</summary>
    public async Task<ProcessResult> RunFixedAsync(string serial, bool fastboot, IReadOnlyList<string> words, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serial);
        ArgumentNullException.ThrowIfNull(words);
        // adb goes through the server that already runs, like every other command: ours would kill another tool's
        if (!fastboot) return await Adb(Short, ct, ["-s", serial, .. words]).ConfigureAwait(false);
        if (FastbootPath is null) return ProcessResult.NotStarted("fastboot not found");
        return await ProcessRunner.RunAsync(FastbootPath, ["-s", serial, .. words], Short, ct).ConfigureAwait(false);
    }

    /// <summary>One shell command line typed by the technician; adb passes it to the phone's shell as is.</summary>
    public Task<ProcessResult> ShellLineAsync(string serial, string commandLine, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serial);
        return Adb(TimeSpan.FromSeconds(60), ct, "-s", serial, "shell", commandLine);
    }

    public async Task<IReadOnlyList<string>> FastbootDevicesAsync(CancellationToken ct = default)
    {
        if (FastbootPath is null) return Array.Empty<string>();
        var r = await ProcessRunner.RunAsync(FastbootPath, ["devices"], Short, ct).ConfigureAwait(false);
        return r.Lines.Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                      .Where(t => t.Length >= 2 && t[1].Equals("fastboot", StringComparison.OrdinalIgnoreCase))
                      .Select(t => t[0]).ToList();
    }

    public async Task<FastbootCard?> ReadFastbootAsync(string serial, CancellationToken ct = default)
    {
        if (FastbootPath is null) return null;
        var r = await ProcessRunner.RunAsync(FastbootPath, ["-s", serial, "getvar", "all"], Long, ct).ConfigureAwait(false);
        return FastbootCard.FromVars(serial, AdbParse.FastbootVars(r.Lines));
    }
}
