namespace Bullseye.Control.Host.Integration;

/// <summary>
/// Where a program stopped reading the changes of events: the journal it read and the number of the last change it has. Outside it is one
/// opaque word (<see cref="EventCursors"/>), which a program keeps and sends back as it is.
/// </summary>
public sealed record EventCursor(string Journal, long Change);
