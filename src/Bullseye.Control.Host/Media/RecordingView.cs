using System.Globalization;
using System.Text.RegularExpressions;

namespace Bullseye.Control.Host.Media;

/// <summary>
/// One of D19's views of a recorded segment, as the browser asked for it and the media core is asked in turn:
/// <c>tracks=all</c> with <see cref="Audio"/> <c>pass</c> or <c>&lt;codec&gt;@&lt;rate&gt;/&lt;channels&gt;</c>, and
/// <see cref="After"/> only with a format. The default view (no parameters, or <c>tracks=video</c>) is no view at all.
/// The query sent upstream is built from these fields, never passed on as it came.
/// </summary>
public sealed partial record RecordingView(string Audio, int? After)
{
    /// <summary>The query string for the media core, without its <c>?</c>.</summary>
    public string Query => After is { } after
        ? string.Create(CultureInfo.InvariantCulture, $"tracks=all&audio={Uri.EscapeDataString(Audio)}&after={after}")
        : $"tracks=all&audio={Uri.EscapeDataString(Audio)}";

    /// <summary>
    /// The view the browser's three values say: null with true for the default view; false for a combination D19 does not
    /// have, or a value that cannot be one (the media core says which formats it can make).
    /// </summary>
    public static bool TryParse(string? tracks, string? audio, string? after, out RecordingView? view)
    {
        view = null;
        tracks = string.IsNullOrEmpty(tracks) ? null : tracks;
        audio = string.IsNullOrEmpty(audio) ? null : audio;
        after = string.IsNullOrEmpty(after) ? null : after;
        if (tracks is null or "video")
        {
            return audio is null && after is null;
        }

        if (tracks != "all" || audio is null || (audio != "pass" && !Format().IsMatch(audio)))
        {
            return false;
        }

        int? count = null;
        if (after is not null)
        {
            if (audio == "pass" || !int.TryParse(after, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
            {
                return false;
            }

            count = parsed;
        }

        view = new RecordingView(audio, count);
        return true;
    }

    [GeneratedRegex("^[A-Za-z0-9.-]{1,16}@[0-9]{1,6}/[0-9]$", RegexOptions.CultureInvariant)]
    private static partial Regex Format();
}
