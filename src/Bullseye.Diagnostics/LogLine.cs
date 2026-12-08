using Microsoft.Extensions.Logging;

namespace Bullseye.Diagnostics;

/// <summary>
/// One log line that passed the rules. <see cref="Properties"/> holds the named values of
/// every active scope and of the message, the message winning a shared name, with their CLR
/// types kept (numbers stay numbers); <see cref="Template"/> is the message's
/// <c>{OriginalFormat}</c>, when it has one.
/// </summary>
public sealed record LogLine(
    DateTimeOffset Time,
    LogLevel Level,
    string Category,
    EventId EventId,
    string? Template,
    string Message,
    IReadOnlyDictionary<string, object?> Properties,
    Exception? Exception);
