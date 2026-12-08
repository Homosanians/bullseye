namespace Bullseye.Diagnostics;

/// <summary>Deletes old host log files by age.</summary>
public static class HostLogPruner
{
    /// <summary>Deletes the old files in <paramref name="logsDirectory"/>; returns the deleted paths.</summary>
    public static IReadOnlyList<string> Prune(string logsDirectory, DateTimeOffset now, int days) =>
        throw new NotImplementedException();
}
