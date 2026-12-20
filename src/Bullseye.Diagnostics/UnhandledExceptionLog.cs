using Microsoft.Extensions.Logging;

namespace Bullseye.Diagnostics;

/// <summary>
/// The last line of a process that ends on an exception nothing caught: a Critical line with the exception, then up to
/// <see cref="FlushWait"/> for the file writer to put it on the disk before the runtime ends the process.
/// </summary>
public static partial class UnhandledExceptionLog
{
    /// <summary>How long the last line may hold up the end of the process.</summary>
    public static readonly TimeSpan FlushWait = TimeSpan.FromSeconds(1);

    /// <summary>Writes the last line from the process's unhandled-exception event, for the rest of the process's life.</summary>
    public static void Attach(ILogger logger, JsonLinesFileWriter writer)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(writer);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(logger, writer, e.ExceptionObject);
    }

    /// <summary>What the event does. Never throws: the process is ending anyway.</summary>
    /// <param name="thrown">What was thrown; another language may throw an object that is no exception.</param>
    public static void Write(ILogger logger, JsonLinesFileWriter writer, object? thrown)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(writer);
        try
        {
            if (thrown is Exception exception)
            {
                Unhandled(logger, exception);
            }
            else
            {
                UnhandledObject(logger, thrown?.GetType().FullName ?? "null");
            }
        }
        catch (Exception)
        {
            // A logger that fails here has nothing left to tell; the flush below still runs.
        }

        writer.Flush(FlushWait);
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "The process ends on an exception nothing caught")]
    private static partial void Unhandled(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The process ends on a thrown {Thrown} that nothing caught")]
    private static partial void UnhandledObject(ILogger logger, string thrown);
}
