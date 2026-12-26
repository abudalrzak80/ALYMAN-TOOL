using System.Security.Cryptography;
using Alyman.Core.Updates;

namespace Alyman.Windows;

/// <summary>A downloaded, verified update that is already in place for the next start.</summary>
public sealed record StagedUpdate(string Version, string Notes);

/// <summary>What the last check found.</summary>
public enum UpdateOutcome
{
    NotChecked,
    UpToDate,
    Staged,
    FeedUnavailable,
    BadSignature,
    BadDownload,
    Blocked,
}

/// <summary>How this start relates to the last update.</summary>
public enum StartupState
{
    /// <summary>No update waiting to be confirmed.</summary>
    Normal,
    /// <summary>First starts of a new version: the previous exe is kept until this one shows its window.</summary>
    Trial,
    /// <summary>The new version failed to start too often; the previous exe is back and must be started.</summary>
    RolledBack,
}

public sealed record StartupResult(StartupState State, string Version);

/// <summary>
/// Silent updates. Downloads the newer exe in the background, checks its signature, size and SHA-256, and keeps it
/// beside the running one as ALYMAN.exe.next (its version in ALYMAN.exe.next.ver). The running exe is never touched:
/// a single-file .NET program loads its parts from its own file by name as it needs them, so renaming it while it
/// runs breaks every part it has not loaded yet (a repair failed that way right after an update was staged).
/// At the restart the new exe is started from ALYMAN.exe.next with <see cref="ApplyArg"/>; it waits for the old one to
/// end, then ALYMAN.exe → ALYMAN.exe.old and a copy of itself takes the name (<see cref="ApplyStaged"/>), and that
/// copy starts. ALYMAN.exe.pending marks the new version as on trial: the .old file is kept until the new version
/// confirms that its window came up. If it fails to start <see cref="MaxTrialStarts"/> times, the previous exe is
/// put back and that version goes to ALYMAN.exe.skip so it is not downloaded again.
/// </summary>
public sealed class Updater : IDisposable
{
    private readonly Uri _feed;
    private readonly IReadOnlyList<byte[]> _keys;
    private readonly string _exePath;
    private readonly Version _current;
    private readonly HttpClient _http;

    /// <param name="keys">The trusted public keys (see <see cref="UpdateManifest.ParseKeys"/>); an update signed by any of them is accepted.</param>
    public Updater(Uri feed, IReadOnlyList<byte[]> keys, string exePath, Version current)
        : this(feed, keys, exePath, current, new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { }

    /// <param name="handler">The HTTP stack; tests pass a fake one.</param>
    public Updater(Uri feed, IReadOnlyList<byte[]> keys, string exePath, Version current, HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0) throw new ArgumentException("at least one trusted key is needed", nameof(keys));
        _feed = feed;
        _keys = keys;
        _exePath = exePath;
        _current = current;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.Add("User-Agent", "ALYMAN-Updater");
    }

    /// <summary>Starts of a new version that may end without confirmation before the previous exe comes back.</summary>
    public const int MaxTrialStarts = 2;

    public UpdateOutcome LastOutcome { get; private set; }

    /// <summary>A download that brings nothing for this long is given up.</summary>
    public TimeSpan Silence { get; init; } = CatalogFetcher.Silence;

    /// <summary>The version this updater already put in place; it is never staged twice (that would end its trial).</summary>
    private string? _stagedVersion;

    public void Dispose() => _http.Dispose();

    /// <summary>The argument of the new exe started from ALYMAN.exe.next: --apply-update &lt;version&gt; [restart arguments].</summary>
    public const string ApplyArg = "--apply-update";

    /// <summary>Removes what the last update left behind. Never throws.</summary>
    public static void CleanUp(string exePath)
    {
        TryDelete(exePath + ".old");
        TryDelete(exePath + ".bad");
        TryDelete(exePath + ".next");
        TryDelete(exePath + ".next.ver");
    }

    /// <summary>A version string as the feed gives it (digits and dots), so nothing else ever reaches a command line.</summary>
    public static bool IsVersion(string? v) =>
        !string.IsNullOrEmpty(v) && v.Length <= 32 && v.All(c => char.IsAsciiDigit(c) || c == '.') && System.Version.TryParse(v, out _);

    /// <summary>
    /// The version waiting in ALYMAN.exe.next, taken: its .ver file is removed at once, so a new exe that cannot
    /// start is never started again at every start (the old one simply keeps running). Null when none waits;
    /// a leftover .next without its version is removed.
    /// </summary>
    public static string? TakeStaged(string exePath)
    {
        string next = exePath + ".next", ver = next + ".ver";
        try
        {
            string? v = File.Exists(ver) ? File.ReadAllText(ver).Trim() : null;
            TryDelete(ver);
            if (File.Exists(next) && IsVersion(v)) return v;
            TryDelete(next);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Run by the new exe from ALYMAN.exe.next once the old one ended: the old exe → .old, a copy of the new one takes
    /// its name, and the trial starts. The running file (.next) is only read. On any failure the old exe is put back.
    /// True when the new version is in place.
    /// </summary>
    public static bool ApplyStaged(string nextPath, string version)
    {
        ArgumentNullException.ThrowIfNull(nextPath);
        if (!nextPath.EndsWith(".next", StringComparison.OrdinalIgnoreCase) || !IsVersion(version) || !File.Exists(nextPath)) return false;
        string exe = nextPath[..^".next".Length], old = exe + ".old";
        TryDelete(old);
        TryDelete(exe + ".bad");
        TryDelete(exe + ".pending");
        bool had = File.Exists(exe);
        try
        {
            if (had) File.Move(exe, old);
            try { File.Copy(nextPath, exe); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                TryDelete(exe);
                if (had) File.Move(old, exe);              // put the working exe back
                return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        // the trial marker: without it the new version simply runs and the old exe is removed at its start
        if (had)
        {
            try { File.WriteAllLines(exe + ".pending", [version, "0"]); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return true;
    }

    /// <summary>
    /// Called first thing at every start. Counts starts of a version on trial and, after
    /// <see cref="MaxTrialStarts"/> starts that never confirmed, puts the previous exe back. Never throws.
    /// </summary>
    public static StartupResult Startup(string exePath)
    {
        string pending = exePath + ".pending", old = exePath + ".old";
        try
        {
            if (!File.Exists(pending)) { CleanUp(exePath); return new(StartupState.Normal, string.Empty); }
            string[] lines = File.ReadAllLines(pending);
            string version = lines.Length > 0 ? lines[0].Trim() : string.Empty;
            int starts = lines.Length > 1 && int.TryParse(lines[1], out int n) ? n : 0;
            if (!File.Exists(old)) { TryDelete(pending); return new(StartupState.Normal, version); }
            if (starts >= MaxTrialStarts)
            {
                File.Move(exePath, exePath + ".bad", overwrite: true);
                try { File.Move(old, exePath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    File.Move(exePath + ".bad", exePath);   // keep at least the one we have
                    throw;
                }
                File.WriteAllText(exePath + ".skip", version);
                TryDelete(pending);
                return new(StartupState.RolledBack, version);
            }
            File.WriteAllLines(pending, [version, (starts + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            return new(StartupState.Trial, version);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(StartupState.Normal, string.Empty);
        }
    }

    /// <summary>The new version is up and working: forget the trial and remove the previous exe. True when a trial ended.</summary>
    public static bool Confirm(string exePath)
    {
        if (!File.Exists(exePath + ".pending")) return false;
        TryDelete(exePath + ".pending");
        CleanUp(exePath);
        return true;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private bool IsBlocked(string version)
    {
        try { return File.Exists(_exePath + ".skip") && File.ReadAllText(_exePath + ".skip").Trim() == version; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Checks the feed; when a newer signed version exists, downloads, verifies and installs it. Null when nothing changed.</summary>
    public async Task<StagedUpdate?> CheckAndStageAsync(CancellationToken ct)
    {
        LastOutcome = UpdateOutcome.NotChecked;
        string json;
        using (var probe = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            probe.CancelAfter(TimeSpan.FromSeconds(20));
            using var resp = await _http.GetAsync(_feed, HttpCompletionOption.ResponseHeadersRead, probe.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength > 64 * 1024) return Outcome(UpdateOutcome.FeedUnavailable);
            json = await resp.Content.ReadAsStringAsync(probe.Token).ConfigureAwait(false);
        }
        var m = UpdateManifest.Parse(json);
        if (m is null) return Outcome(UpdateOutcome.FeedUnavailable);
        if (!m.IsNewerThan(_current)) return Outcome(UpdateOutcome.UpToDate);
        if (_stagedVersion == m.Version) return Outcome(UpdateOutcome.UpToDate);
        if (!m.SignedByAny(_keys)) return Outcome(UpdateOutcome.BadSignature);
        if (IsBlocked(m.Version)) return Outcome(UpdateOutcome.Blocked);

        string dir = Path.GetDirectoryName(_exePath)!;
        string part = _exePath + ".download";
        try
        {
            // a line that goes silent half way is given up: the next check, some hours later, tries again
            using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
            quiet.CancelAfter(Silence);
            using (var resp = await _http.GetAsync(new Uri(m.Url), HttpCompletionOption.ResponseHeadersRead, quiet.Token).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(quiet.Token).ConfigureAwait(false);
                await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                var buf = new byte[1 << 16];
                long total = 0;
                int n;
                while ((n = await src.ReadAsync(buf, quiet.Token).ConfigureAwait(false)) > 0)
                {
                    quiet.CancelAfter(Silence);
                    total += n;
                    if (total > m.Size) return Outcome(UpdateOutcome.BadDownload);   // more than announced: not our file
                    await dst.WriteAsync(buf.AsMemory(0, n), quiet.Token).ConfigureAwait(false);
                }
                if (total != m.Size) return Outcome(UpdateOutcome.BadDownload);
            }
            string hash;
            await using (var f = File.OpenRead(part))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false)).ToLowerInvariant();
            if (hash != m.Sha256) return Outcome(UpdateOutcome.BadDownload);

            // beside the running exe, never over it (see the class summary); the swap happens at the restart
            TryDelete(_exePath + ".next.ver");
            File.Move(part, _exePath + ".next", overwrite: true);
            File.WriteAllText(_exePath + ".next.ver", m.Version);
            LastOutcome = UpdateOutcome.Staged;
            _stagedVersion = m.Version;
            return new StagedUpdate(m.Version, m.Notes);
        }
        finally
        {
            TryDelete(part);
        }
    }

    private StagedUpdate? Outcome(UpdateOutcome o)
    {
        LastOutcome = o;
        return null;
    }
}
