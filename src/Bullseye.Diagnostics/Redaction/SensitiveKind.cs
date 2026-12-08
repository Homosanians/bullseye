namespace Bullseye.Diagnostics.Redaction;

/// <summary>What a sensitive value is; it chooses the token the value becomes.</summary>
public enum SensitiveKind
{
    Camera,
    Zone,
    User,
    Person,
    Plate,
    Serial,
    Mac,
    Email,
    Host,
    Address,
    Path,
    Text,
}
