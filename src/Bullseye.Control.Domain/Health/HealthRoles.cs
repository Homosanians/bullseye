using Bullseye.Control.Domain.Settings;
using Bullseye.Media.Domain;

namespace Bullseye.Control.Domain.Health;

/// <summary>What a camera asks of one of its streams: whether it is recorded, and whether detection reads it.</summary>
public sealed record StreamDuty(StreamRole Stream, bool Recorded, bool FeedsAnalysis);

/// <summary>Which streams a camera is judged on: those it is set to use. A camera set to record nothing raises nothing.</summary>
public static class HealthRoles
{
    /// <summary>
    /// The camera's streams and what each is for: main always, and sub when the camera has one. Empty for a camera whose recording
    /// mode is never: the device page already shows it as disabled.
    /// </summary>
    public static IReadOnlyList<StreamDuty> Of(EffectiveSettings s, bool hasSub)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Mode == RecordingMode.Never)
        {
            return [];
        }

        StreamRole? analysis = s.DetectionEnabled ? AnalysisStream(hasSub) : null;
        var duties = new List<StreamDuty> { Duty(StreamRole.Main) };
        if (hasSub)
        {
            duties.Add(Duty(StreamRole.Sub));
        }

        return duties;

        StreamDuty Duty(StreamRole role) => new(role, s.Streams.Includes(role), analysis == role);
    }

    /// <summary>
    /// The stream detection reads: the sub stream. The media core feeds the AI host only a camera's sub stream, and refuses a camera
    /// without one, so a camera with no sub stream feeds no analysis.
    /// </summary>
    public static StreamRole? AnalysisStream(bool hasSub) => hasSub ? StreamRole.Sub : null;
}

/// <summary>When cameras going down together count as one problem.</summary>
public static class HealthGroups
{
    /// <summary>
    /// How many cameras must go down together: <paramref name="groupCount"/>, or half of the expected cameras when that is fewer, and
    /// never below 2. A box with fewer than 2 expected cameras has no group.
    /// </summary>
    public static int Threshold(int groupCount, int expectedCameras) =>
        expectedCameras < 2 ? int.MaxValue : Math.Max(2, Math.Min(groupCount, expectedCameras / 2));
}
