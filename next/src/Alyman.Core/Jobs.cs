namespace Alyman.Core;

public enum LogKind { Head, Info, Ok, Warn, Bad, Note, Progress }

/// <summary>Where a long job writes what it is doing, line by line, for the technician to watch.</summary>
public interface IJobLog
{
    void Write(LogKind kind, string text);
}

/// <summary>A place the technician may want to open after a job (a folder to unpack drivers into, a download page).</summary>
public sealed record JobLink(string Kind, string Target, string Label);

public sealed record JobResult(bool Ok, bool RestartNeeded, IReadOnlyList<JobLink> Links)
{
    public static JobResult Done(bool ok, bool restart = false) => new(ok, restart, Array.Empty<JobLink>());
}
