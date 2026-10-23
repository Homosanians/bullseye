namespace Bullseye.Media.Retention;

/// <summary>
/// How the space limit is divided between cameras under <see cref="RetentionStrategy.Space"/>
/// (<c>retention.camera_sharing</c>).
/// </summary>
public enum CameraSharing
{
    /// <summary>Every camera keeps the same number of days of low quality footage; busy cameras get more of the disk.</summary>
    EqualTime,

    /// <summary>Every camera gets the same number of bytes; busy cameras keep fewer days.</summary>
    EqualSpace,
}
