namespace Alyman.Core.Pc;

/// <summary>
/// What ALYMAN is doing right now, by name ("قراءة أجهزة USB", "مهمة pc.heal"…). Costs nothing while nothing happens;
/// the stall watch writes it down when the PC hangs, so the log says whether ALYMAN had a part in it.
/// </summary>
public static class Doing
{
    private static readonly object Gate = new();
    private static readonly List<(int Id, string Name, long Since)> Now = [];
    private static int _next;

    public static IDisposable Begin(string name)
    {
        lock (Gate)
        {
            int id = ++_next;
            Now.Add((id, name, Environment.TickCount64));
            return new Scope(id);
        }
    }

    /// <summary>The names of what runs now, with how long each has been running; empty when ALYMAN is at rest.</summary>
    public static string Current()
    {
        lock (Gate)
        {
            long t = Environment.TickCount64;
            return string.Join("، ", Now.Select(n => n.Name + " (" + ((t - n.Since) / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ث)"));
        }
    }

    private sealed class Scope(int id) : IDisposable
    {
        public void Dispose() { lock (Gate) Now.RemoveAll(n => n.Id == id); }
    }
}
