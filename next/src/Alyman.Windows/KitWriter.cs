using Alyman.Core;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>Writes the files of one kit, keeps the fingerprint of each as it was read, and reads them all back from the drive.</summary>
internal sealed class KitWriter(string kit, CancellationToken ct)
{
    /// <summary>The drive is full or gone: there is no use in going on.</summary>
    internal sealed class StoppedException(string message) : Exception(message);

    private readonly List<(KitFile File, string? From)> _files = [];
    private readonly List<(string What, string Why)> _failed = [];

    public IReadOnlyList<KitFile> Files => _files.Select(f => f.File).ToList();
    public IReadOnlyList<(string What, string Why)> Failed => _failed;
    public long Bytes => _files.Sum(f => f.File.Bytes);

    public void Fail(string what, string why) => _failed.Add((what, why));

    public bool Add(string from, string rel)
    {
        ct.ThrowIfCancellationRequested();
        if (Try(from, rel) is not { } file) return false;
        _files.Add((file, from));
        return true;
    }

    private KitFile? Try(string from, string rel)
    {
        if (!KitRules.IsInside(rel)) { Fail(from, "اسم الملف ما بينقرأ بويندوز"); return null; }
        for (int turn = 1; ; turn++)
        {
            try { return KitCopy.Copy(from, Path.Combine(kit, rel), rel, ct); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Stop(e);
                if (turn == 1 && e is IOException and not FileNotFoundException) { Thread.Sleep(300); continue; }       // a program had it for a moment
                Fail(from, e.Message);
                return null;
            }
        }
    }

    private void Stop(Exception e) => StopIfLost(e, kit);

    /// <summary>Throws <see cref="StoppedException"/> when the drive of <paramref name="folder"/> is full or gone; any other trouble is that one file's.</summary>
    public static void StopIfLost(Exception e, string folder)
    {
        const int DiskFull = unchecked((int)0x80070070), HandleDiskFull = unchecked((int)0x80070027);
        if (e.HResult is DiskFull or HandleDiskFull) throw new StoppedException("القرص امتلأ بنص الشغل: فضّي مكان أو استعمل هارد أكبر");
        if (!Directory.Exists(folder)) throw new StoppedException("القرص انفصل بنص الشغل: ثبّته (بدون موزّع USB) وجرّب من جديد");
    }

    /// <summary>
    /// Files that somebody else wrote into the kit (Windows' export of the drivers, the lists). When
    /// <paramref name="original"/> knows the folder they came from, that is what they are held against.
    /// </summary>
    public void AddMade(string path, Func<string, string?>? original = null)
    {
        if (File.Exists(path)) { Made(path, null); return; }
        if (!Directory.Exists(path)) return;
        var twins = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in KitCopy.Look(path, ct: ct).Files)
        {
            string top = Path.Combine(path, f.Rel.Split(Path.DirectorySeparatorChar)[0]);
            if (!twins.TryGetValue(top, out string? twin)) twins[top] = twin = original?.Invoke(top);
            string? from = twin is null ? null : Path.Combine(twin, Path.GetRelativePath(top, f.Path));
            Made(f.Path, from is not null && File.Exists(from) ? from : null);
        }
    }

    private void Made(string path, string? from)
    {
        string rel = Path.GetRelativePath(kit, path);
        try
        {
            var (sha, size) = KitCopy.Fingerprint(from ?? path, ct);
            _files.Add((new KitFile(sha, size, rel), from));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Stop(e); Fail(rel, e.Message); }
    }

    /// <summary>Reads every file back. One that is not as it was written is written once more; when that does not help it leaves the list and counts as failed.</summary>
    public void Check(KitCopy.Pace pace, IJobLog log)
    {
        int again = 0;
        for (int i = 0; i < _files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (file, from) = _files[i];
            if (!Same(file))
            {
                again++;
                string path = Path.Combine(kit, file.Path);
                if (from is null) Fail(file.Path, "القرص رجّعه غير ما انكتب");
                else
                {
                    try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Stop(e); }
                    int before = _failed.Count;
                    if (Try(from, file.Path) is { } second && Same(second)) { _files[i] = (second, from); pace.Add(second.Bytes); continue; }
                    if (_failed.Count == before) Fail(file.Path, "القرص رجّعه غير ما انكتب، مرتين");
                }
                _files.RemoveAt(i--);
                continue;
            }
            pace.Add(file.Bytes);
        }
        if (again > 0) log.Write(LogKind.Warn, "  " + again.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ملف ما انكتب صح من أول مرة: هالفلاشة تعبانة، الأحسن تستعمل غيرها");
    }

    private bool Same(KitFile file)
    {
        try
        {
            var (sha, size) = KitCopy.Fingerprint(Path.Combine(kit, file.Path), ct);
            return size == file.Bytes && sha == file.Sha256;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Stop(e); return false; }
    }
}
