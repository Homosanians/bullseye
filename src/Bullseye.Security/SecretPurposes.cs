namespace Bullseye.Security;

/// <summary>
/// What a <see cref="SecretBox"/> is for: every label in use, in one place, so that no two uses
/// share one by accident.
/// <para>
/// A label is part of what every seal authenticates. Changing one, even by a letter or its case,
/// makes everything already sealed under it unreadable: cameras must be logged in to again, the
/// media core forgets its saved configuration. A label is never changed and never used again for
/// something else; a new use gets a new constant here.
/// </para>
/// </summary>
public static class SecretPurposes
{
    /// <summary>A camera's login, sealed by the control plane into its database, with the camera id as associated data.</summary>
    public const string CameraCredential = "camera-credential";

    /// <summary>The configuration the media core last applied, sealed into the file it starts from when the control plane is away.</summary>
    public const string AppliedConfiguration = "applied-configuration";

    /// <summary>The SMTP password, sealed by the control plane into its database, with "mail-server" as associated data.</summary>
    public const string MailCredential = "mail-credential";

    /// <summary>A token in a cookie that crosses the network over plain HTTP, sealed by the control plane, with the cookie's name as associated data.</summary>
    public const string PlainHttpCookie = "plain-http-cookie";

    /// <summary>The place in the event journal that a program is given to go on from, sealed by the control plane, with no associated data.</summary>
    public const string EventCursor = "event-cursor";
}
