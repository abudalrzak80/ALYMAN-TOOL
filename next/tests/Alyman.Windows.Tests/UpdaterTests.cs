using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Alyman.Core.Updates;

namespace Alyman.Windows.Tests;

public sealed class UpdaterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "alyman-upd-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly byte[] NewExe = "new version bytes"u8.ToArray();
    private static readonly Uri Feed = new("https://updates.example/latest.json");

    public UpdaterTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Exe, "old version");
    }

    private string Exe => Path.Combine(_dir, "ALYMAN.exe");

    public void Dispose()
    {
        _key.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private sealed class Fake(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(answer(r.RequestUri!));
    }

    private Updater Make(string version = "11.1.0", byte[]? served = null, string? hash = null, ECDsa? signer = null, string? exe = null, IReadOnlyList<byte[]>? trusted = null)
    {
        hash ??= Convert.ToHexString(SHA256.HashData(NewExe)).ToLowerInvariant();
        long size = NewExe.Length;
        string sig = Convert.ToBase64String((signer ?? _key).SignData(UpdateManifest.SignedBytes(version, hash, size), HashAlgorithmName.SHA256));
        string json = JsonSerializer.Serialize(new { version, url = "https://updates.example/ALYMAN.exe", sha256 = hash, size, notes = "n", signature = sig });
        var handler = new Fake(u => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = u.AbsolutePath.EndsWith(".json", StringComparison.Ordinal) ? new StringContent(json) : new ByteArrayContent(served ?? NewExe),
        });
        return new Updater(Feed, trusted ?? [_key.ExportSubjectPublicKeyInfo()], exe ?? Exe, new Version(11, 0, 0, 0), handler);
    }

    /// <summary>A line that is open and brings nothing more.</summary>
    private sealed class Silent : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { await Task.Delay(Timeout.Infinite, ct); return 0; }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    }

    [Fact]
    public async Task A_download_that_goes_silent_is_given_up_and_tried_again_later()
    {
        bool silent = true;
        string hash = Convert.ToHexString(SHA256.HashData(NewExe)).ToLowerInvariant();
        string json = JsonSerializer.Serialize(new { version = "11.1.0", url = "https://updates.example/ALYMAN.exe", sha256 = hash, size = NewExe.Length, notes = "n",
            signature = Convert.ToBase64String(_key.SignData(UpdateManifest.SignedBytes("11.1.0", hash, NewExe.Length), HashAlgorithmName.SHA256)) });
        using var u = new Updater(Feed, [_key.ExportSubjectPublicKeyInfo()], Exe, new Version(11, 0, 0, 0), new Fake(a => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = a.AbsolutePath.EndsWith(".json", StringComparison.Ordinal) ? new StringContent(json) : silent ? new StreamContent(new Silent()) : new ByteArrayContent(NewExe),
        })) { Silence = TimeSpan.FromMilliseconds(300) };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => u.CheckAndStageAsync(CancellationToken.None));
        Assert.False(File.Exists(Exe + ".download"));
        silent = false;
        Assert.Equal("11.1.0", (await u.CheckAndStageAsync(CancellationToken.None))!.Version);
    }

    [Fact]
    public async Task An_update_signed_by_the_backup_key_is_accepted()
    {
        using var backup = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var u = Make(signer: backup, trusted: [_key.ExportSubjectPublicKeyInfo(), backup.ExportSubjectPublicKeyInfo()]);
        Assert.Equal("11.1.0", (await u.CheckAndStageAsync(CancellationToken.None))!.Version);
        Assert.Equal(NewExe, await File.ReadAllBytesAsync(Exe + ".next"));
    }

    /// <summary>What the restart does: the version is taken, and the new exe (from .next) swaps itself in.</summary>
    private void Restart(string? exe = null)
    {
        exe ??= Exe;
        string? v = Updater.TakeStaged(exe);
        Assert.NotNull(v);
        Assert.True(Updater.ApplyStaged(exe + ".next", v!));
    }

    [Fact]
    public async Task The_running_exe_is_never_touched_until_the_restart()
    {
        // a single-file app loads its parts from its own file by name: renaming it while it runs broke a repair
        using var u = Make();
        Assert.NotNull(await u.CheckAndStageAsync(CancellationToken.None));
        Assert.Equal("old version", await File.ReadAllTextAsync(Exe));
        Assert.False(File.Exists(Exe + ".old"));
        Assert.False(File.Exists(Exe + ".pending"));
        Assert.Equal("11.1.0", await File.ReadAllTextAsync(Exe + ".next.ver"));
    }

    [Fact]
    public async Task A_staged_version_is_taken_once_so_a_broken_one_never_loops()
    {
        using (var u = Make()) await u.CheckAndStageAsync(CancellationToken.None);
        Assert.Equal("11.1.0", Updater.TakeStaged(Exe));
        Assert.Null(Updater.TakeStaged(Exe));                       // the new exe never came: the old one just runs
        File.WriteAllText(Exe + ".next.ver", "11.1.0 & del *");      // never anything but a version on a command line
        Assert.Null(Updater.TakeStaged(Exe));
        Assert.False(File.Exists(Exe + ".next"));                    // the leftover is removed
        Assert.False(Updater.ApplyStaged(Exe + ".next", "11.1.0"));
        Assert.Equal("old version", await File.ReadAllTextAsync(Exe));
    }

    [Fact]
    public async Task A_second_check_never_stages_the_same_version_again()
    {
        using var u = Make();
        Assert.NotNull(await u.CheckAndStageAsync(CancellationToken.None));
        Assert.Null(await u.CheckAndStageAsync(CancellationToken.None));
        Assert.Equal("11.1.0", await File.ReadAllTextAsync(Exe + ".next.ver"));            // still waiting for the restart
        Restart();
        Assert.Equal(["11.1.0", "0"], await File.ReadAllLinesAsync(Exe + ".pending"));   // the trial marker
        Assert.Equal("old version", await File.ReadAllTextAsync(Exe + ".old"));            // the way back
    }

    [Fact]
    public void An_updater_without_keys_is_refused() =>
        Assert.Throws<ArgumentException>(() => new Updater(Feed, [], Exe, new Version(11, 0, 0)));

    [Fact]
    public async Task A_good_update_is_swapped_in()
    {
        using var u = Make();
        var s = await u.CheckAndStageAsync(CancellationToken.None);
        Assert.Equal("11.1.0", s!.Version);
        Restart();
        Assert.Equal(NewExe, await File.ReadAllBytesAsync(Exe));
        Assert.Equal("old version", await File.ReadAllTextAsync(Exe + ".old"));
        Assert.False(File.Exists(Exe + ".download"));
        Assert.Equal(UpdateOutcome.Staged, u.LastOutcome);
        Assert.Equal(["11.1.0", "0"], await File.ReadAllLinesAsync(Exe + ".pending"));
    }

    [Fact]
    public async Task A_renamed_exe_still_updates_in_place()
    {
        string renamed = Path.Combine(_dir, "ALYMAN (1).exe");     // what a browser makes of a second download
        File.WriteAllText(renamed, "old version");
        using (var u = Make(exe: renamed)) Assert.NotNull(await u.CheckAndStageAsync(CancellationToken.None));
        Restart(renamed);
        Assert.Equal(NewExe, await File.ReadAllBytesAsync(renamed));
        Assert.Equal(StartupState.Trial, Updater.Startup(renamed).State);
        Assert.True(Updater.Confirm(renamed));
        Assert.False(File.Exists(renamed + ".old"));
        Assert.Equal("old version", await File.ReadAllTextAsync(Exe));   // the other copy is untouched
    }

    [Fact]
    public async Task A_new_version_that_starts_confirms_and_removes_the_old_exe()
    {
        using (var u = Make()) await u.CheckAndStageAsync(CancellationToken.None);
        Restart();
        Assert.Equal(StartupState.Trial, Updater.Startup(Exe).State);
        Assert.True(File.Exists(Exe + ".old"));                 // kept while on trial
        Assert.True(Updater.Confirm(Exe));
        Assert.False(File.Exists(Exe + ".old"));
        Assert.False(File.Exists(Exe + ".pending"));
        Assert.False(Updater.Confirm(Exe));
        Assert.Equal(StartupState.Normal, Updater.Startup(Exe).State);
        Assert.Equal(NewExe, await File.ReadAllBytesAsync(Exe));
    }

    [Fact]
    public async Task A_new_version_that_never_starts_is_rolled_back_and_not_downloaded_again()
    {
        using (var u = Make()) await u.CheckAndStageAsync(CancellationToken.None);
        Restart();
        for (int i = 0; i < Updater.MaxTrialStarts; i++) Assert.Equal(StartupState.Trial, Updater.Startup(Exe).State);
        var r = Updater.Startup(Exe);
        Assert.Equal(StartupState.RolledBack, r.State);
        Assert.Equal("11.1.0", r.Version);
        Assert.Equal("old version", await File.ReadAllTextAsync(Exe));
        Assert.Equal(NewExe, await File.ReadAllBytesAsync(Exe + ".bad"));
        Assert.False(File.Exists(Exe + ".pending"));
        Assert.False(File.Exists(Exe + ".old"));

        using (var again = Make())
        {
            Assert.Null(await again.CheckAndStageAsync(CancellationToken.None));
            Assert.Equal(UpdateOutcome.Blocked, again.LastOutcome);
        }
        Assert.Equal("old version", await File.ReadAllTextAsync(Exe));

        Assert.Equal(StartupState.Normal, Updater.Startup(Exe).State);   // the restored exe starts normally
        Assert.False(File.Exists(Exe + ".bad"));
        using (var later = Make(version: "11.2.0"))                    // a fixed, newer version still comes
            Assert.NotNull(await later.CheckAndStageAsync(CancellationToken.None));
    }

    [Fact]
    public void A_start_without_an_update_or_with_a_lost_old_exe_is_normal()
    {
        Assert.Equal(StartupState.Normal, Updater.Startup(Exe).State);
        File.WriteAllLines(Exe + ".pending", ["11.1.0", "5"]);         // marker without the previous exe: nothing to go back to
        Assert.Equal(StartupState.Normal, Updater.Startup(Exe).State);
        Assert.False(File.Exists(Exe + ".pending"));
        Assert.Equal("old version", File.ReadAllText(Exe));
    }

    [Fact]
    public async Task Tampered_file_wrong_key_or_old_version_change_nothing()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        foreach (var u in new[]
        {
            Make(served: "new versioN bytes"u8.ToArray()),      // same size, different bytes: hash differs
            Make(served: "evil"u8.ToArray()),                   // wrong size
            Make(signer: other),                                // not our key
            Make(version: "11.0.0"),                            // not newer
        })
        {
            using (u)
            {
                Assert.Null(await u.CheckAndStageAsync(CancellationToken.None));
                Assert.NotEqual(UpdateOutcome.Staged, u.LastOutcome);
            }
            Assert.Equal("old version", await File.ReadAllTextAsync(Exe));
            Assert.False(File.Exists(Exe + ".old"));
            Assert.False(File.Exists(Exe + ".next"));
            Assert.False(File.Exists(Exe + ".download"));
        }
    }

    [Fact]
    public async Task Outcomes_say_why_nothing_was_installed()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        (Updater u, UpdateOutcome want)[] cases =
        [
            (Make(version: "11.0.0"), UpdateOutcome.UpToDate),
            (Make(signer: other), UpdateOutcome.BadSignature),
            (Make(served: "evil"u8.ToArray()), UpdateOutcome.BadDownload),
        ];
        foreach (var (u, want) in cases)
            using (u)
            {
                await u.CheckAndStageAsync(CancellationToken.None);
                Assert.Equal(want, u.LastOutcome);
            }
    }
}

public sealed class FileLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "alyman-log-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Writes_one_line_per_message_with_the_error_indented()
    {
        var day = new DateTime(2026, 12, 4, 18, 5, 9);
        var log = FileLog.Open(() => day, Path.Combine(_dir, "a"))!;
        log.Info("تشغيل");
        log.Warn("سطر\nمزيّف [ERR]");
        log.Error("فشل", new InvalidOperationException("boom"));
        string[] lines = File.ReadAllLines(log.FileFor(day));
        Assert.Equal("18:05:09 [INF] تشغيل", lines[0]);
        Assert.Equal("18:05:09 [WRN] سطر ⏎ مزيّف [ERR]", lines[1]);
        Assert.Equal("18:05:09 [ERR] فشل", lines[2]);
        Assert.StartsWith("    System.InvalidOperationException: boom", lines[3], StringComparison.Ordinal);
    }

    [Fact]
    public void Old_files_are_removed_and_a_full_day_stops_growing()
    {
        var today = new DateTime(2026, 12, 4);
        string folder = Path.Combine(_dir, "b");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "alyman-2026-11-01.log"), "old");
        File.WriteAllText(Path.Combine(folder, "alyman-2026-11-25.log"), "recent");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "not ours");
        var log = FileLog.Open(() => today, folder)!;
        Assert.False(File.Exists(Path.Combine(folder, "alyman-2026-11-01.log")));
        Assert.True(File.Exists(Path.Combine(folder, "alyman-2026-11-25.log")));
        Assert.True(File.Exists(Path.Combine(folder, "notes.txt")));

        File.WriteAllBytes(log.FileFor(today), new byte[FileLog.MaxBytes]);
        log.Info("x");
        Assert.Equal(FileLog.MaxBytes, new FileInfo(log.FileFor(today)).Length);
    }

    [Fact]
    public void Falls_back_to_the_next_folder()
    {
        string blocker = Path.Combine(_dir, "file");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(blocker, "a file, not a folder");
        var log = FileLog.Open(null, Path.Combine(blocker, "logs"), Path.Combine(_dir, "c"));
        Assert.Equal(Path.Combine(_dir, "c"), log!.Folder);
    }
}
