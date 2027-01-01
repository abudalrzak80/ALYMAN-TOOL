using System.Text;
using Alyman.Core.Pc;

namespace Alyman.Windows;

/// <summary>«يقلع مع ويندوز»: the logon task of <see cref="StartupTask"/>, made and removed with schtasks.exe.</summary>
public static class AutoStart
{
    private static string Schtasks => Path.Combine(Environment.SystemDirectory, "schtasks.exe");

    /// <summary>Never empty: an empty answer would look like success.</summary>
    private static string Why(ProcessResult r) =>
        string.Join(" ", r.Lines) is { Length: > 0 } said ? said : r.StartError ?? (r.TimedOut ? "ويندوز ما ردّ بالوقت" : "رمز " + r.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Whether the task exists now.</summary>
    public static async Task<bool> IsOnAsync(CancellationToken ct = default)
    {
        var r = await ProcessRunner.RunAsync(Schtasks, ["/Query", "/TN", StartupTask.Name], TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        return r.Ok;
    }

    /// <summary>Makes (or replaces) or removes the task. Returns null when done, else why not.</summary>
    public static async Task<string?> SetAsync(bool on, string exe, CancellationToken ct = default)
    {
        if (!on)
        {
            var d = await ProcessRunner.RunAsync(Schtasks, ["/Delete", "/TN", StartupTask.Name, "/F"], TimeSpan.FromSeconds(15), ProcessRunner.Oem, ct).ConfigureAwait(false);
            return d.Ok || !await IsOnAsync(ct).ConfigureAwait(false) ? null : Why(d);
        }
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        string file = Path.Combine(Path.GetTempPath(), "alyman-startup-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            await File.WriteAllTextAsync(file, StartupTask.Xml(user, exe), Encoding.Unicode, ct).ConfigureAwait(false);
            var r = await ProcessRunner.RunAsync(Schtasks, ["/Create", "/TN", StartupTask.Name, "/XML", file, "/F"], TimeSpan.FromSeconds(20), ProcessRunner.Oem, ct).ConfigureAwait(false);
            return r.Ok ? null : Why(r);
        }
        // a full disk or a locked temp folder is an answer for the menu, not a crash
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
        finally
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
