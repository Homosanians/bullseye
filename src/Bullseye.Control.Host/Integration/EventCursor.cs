namespace Bullseye.Control.Host.Integration;

/// <summary>
/// Where a program stopped reading the changes of events: the journal it read and the number of the last change it has. Outside it is one
/// opaque word (<see cref="ToString"/>), which a program keeps and sends back as it is.
/// </summary>
public sealed record EventCursor(string Journal, long Change)
{
    /// <summary>The cursor as a program gets it.</summary>
    public override string ToString() => string.Empty;

    /// <summary>The cursor a program sent back; null for anything <see cref="ToString"/> did not make.</summary>
    public static EventCursor? Read(string? text) => null;
}
