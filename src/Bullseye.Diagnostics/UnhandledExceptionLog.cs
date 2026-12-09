using Microsoft.Extensions.Logging;

namespace Bullseye.Diagnostics;

/// <summary>The last line of a process that ends on an exception nothing caught.</summary>
public static class UnhandledExceptionLog
{
    /// <summary>Writes the last line from the process's unhandled-exception event.</summary>
    public static void Attach(ILogger logger, JsonLinesFileWriter writer)
    {
    }

    /// <summary>What the event does: a Critical line with the exception, then up to a second for it to reach the file.</summary>
    public static void Write(ILogger logger, JsonLinesFileWriter writer, object? thrown)
    {
    }
}
