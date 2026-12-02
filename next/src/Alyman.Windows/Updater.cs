using System.Security.Cryptography;
using Alyman.Core.Updates;

namespace Alyman.Windows;

/// <summary>A downloaded, verified update that is already in place for the next start.</summary>
public sealed record StagedUpdate(string Version, string Notes);

/// <summary>
/// Silent updates. Downloads the newer exe in the background, checks its signature, size and SHA-256,
/// then swaps it in: a running exe may be renamed on Windows, so ALYMAN.exe → ALYMAN.exe.old and the new
/// file takes its name. The next start runs the new version; the .old file is removed then.
/// </summary>
public sealed class Updater : IDisposable
{
    private readonly Uri _feed;
    private readonly byte[] _publicKey;
    private readonly string _exePath;
    private readonly Version _current;
    private readonly HttpClient _http;

    public Updater(Uri feed, byte[] publicKey, string exePath, Version current)
        : this(feed, publicKey, exePath, current, new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { }

    /// <param name="handler">The HTTP stack; tests pass a fake one.</param>
    public Updater(Uri feed, byte[] publicKey, string exePath, Version current, HttpMessageHandler handler)
    {
        _feed = feed;
        _publicKey = publicKey;
        _exePath = exePath;
        _current = current;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.Add("User-Agent", "ALYMAN-Updater");
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Removes the previous exe left by the last update. Called at start; never throws.</summary>
    public static void CleanUp(string exePath)
    {
        try { File.Delete(exePath + ".old"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Checks the feed; when a newer signed version exists, downloads, verifies and installs it. Null when nothing changed.</summary>
    public async Task<StagedUpdate?> CheckAndStageAsync(CancellationToken ct)
    {
        string json;
        using (var probe = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            probe.CancelAfter(TimeSpan.FromSeconds(20));
            using var resp = await _http.GetAsync(_feed, HttpCompletionOption.ResponseHeadersRead, probe.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength > 64 * 1024) return null;
            json = await resp.Content.ReadAsStringAsync(probe.Token).ConfigureAwait(false);
        }
        var m = UpdateManifest.Parse(json);
        if (m is null || !m.IsNewerThan(_current) || !m.SignatureValid(_publicKey)) return null;

        string dir = Path.GetDirectoryName(_exePath)!;
        string part = Path.Combine(dir, "ALYMAN.exe.download");
        try
        {
            using (var resp = await _http.GetAsync(new Uri(m.Url), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                var buf = new byte[1 << 16];
                long total = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    total += n;
                    if (total > m.Size) return null;       // more than announced: not our file
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                }
                if (total != m.Size) return null;
            }
            string hash;
            await using (var f = File.OpenRead(part))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false)).ToLowerInvariant();
            if (hash != m.Sha256) return null;

            string old = _exePath + ".old";
            CleanUp(_exePath);
            File.Move(_exePath, old);
            try { File.Move(part, _exePath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                File.Move(old, _exePath);                    // put the working exe back
                throw;
            }
            return new StagedUpdate(m.Version, m.Notes);
        }
        finally
        {
            try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
