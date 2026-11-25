using System.Globalization;
using Bullseye.Media.Storage;

namespace Bullseye.Media.Host;

/// <summary>
/// What this build of the media core is, for the release manifest: the schema version of the segment index it writes. Printed by
/// <c>--release-facts</c> as one compact JSON line, <c>{"index":N}</c>; <c>deploy/release/make-release-json.sh</c> copies it into
/// <c>release.json</c> (<c>schemas.index</c>), where the updater compares it to tell whether a rollback must rebuild the index.
/// </summary>
public static class MediaReleaseFacts
{
    /// <summary>The facts as one line of JSON.</summary>
    public static string Json() => "{\"index\":" + SegmentIndexSchema.Version.ToString(CultureInfo.InvariantCulture) + "}";
}
