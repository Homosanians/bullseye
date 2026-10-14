namespace Bullseye.Control.Domain.Cameras;

/// <summary>The wizard's default roles: the profile with the most pixels is main, the one with the fewest is sub.</summary>
public static class StreamRoleDefaults
{
    /// <summary>
    /// Main is the profile with the most pixels, sub the one with the fewest; among equals (and
    /// sizes the camera did not report count as equal) the camera's order decides, which is main
    /// first and sub second on every camera seen. One profile is both.
    /// </summary>
    /// <exception cref="ArgumentException">There is no profile.</exception>
    public static (string Main, string Sub) Choose(IReadOnlyList<(string Token, int? Width, int? Height)> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (profiles.Count == 0)
        {
            throw new ArgumentException("A camera without a profile has no stream.", nameof(profiles));
        }

        static long Pixels((string Token, int? Width, int? Height) profile) => (long)Math.Max(profile.Width ?? 0, 0) * Math.Max(profile.Height ?? 0, 0);

        int main = 0;
        for (int index = 1; index < profiles.Count; index++)
        {
            if (Pixels(profiles[index]) > Pixels(profiles[main]))
            {
                main = index;
            }
        }

        int sub = -1;
        for (int index = 0; index < profiles.Count; index++)
        {
            if (index != main && (sub < 0 || Pixels(profiles[index]) < Pixels(profiles[sub])))
            {
                sub = index;
            }
        }

        return (profiles[main].Token, profiles[sub < 0 ? main : sub].Token);
    }
}
