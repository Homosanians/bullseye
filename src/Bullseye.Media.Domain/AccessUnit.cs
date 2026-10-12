namespace Bullseye.Media.Domain;

/// <summary>Which of a camera's streams a packet or segment belongs to.</summary>
public enum StreamRole
{
    Main,
    Sub,
}

/// <summary>
/// One encoded frame, already placed on the unified timeline. This is the normalized
/// form every ingest driver produces. <paramref name="Data"/> must not be changed
/// after the unit is handed over.
/// </summary>
public sealed record AccessUnit(MediaTime Time, bool IsKeyframe, ReadOnlyMemory<byte> Data);
