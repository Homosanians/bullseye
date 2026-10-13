using System.Globalization;

namespace Bullseye.Media.Domain;

/// <summary>Identifies one recorded segment: which camera, which stream, and when it starts.</summary>
public readonly record struct SegmentId(string CameraId, StreamRole Stream, DateTimeOffset StartUtc);

/// <summary>
/// Where a segment lives on a volume, relative to the volume root:
/// <c>camera/stream/yyyy-MM-dd/HH/yyyyMMddTHHmmssfffZ.mp4</c>. The path carries
/// everything in <see cref="SegmentId"/>, so the index can be rebuilt by scanning.
/// Day and hour are always UTC, so a daylight-saving change neither repeats nor skips a directory.
/// </summary>
public static class SegmentPath
{
    private const string DayFormat = "yyyy-MM-dd";
    private const string HourFormat = "HH";
    private const string FileFormat = "yyyyMMdd'T'HHmmssfff'Z'";
    private const string Extension = ".mp4";
    private const int MaxCameraIdLength = 64;

    /// <summary>
    /// Camera ids become directory names, so they are limited to lowercase letters, digits,
    /// '-' and '_', must start with a letter or digit, are at most 64 characters, and are not a name
    /// Windows reserves for a device (con, prn, aux, nul, com0-9, lpt0-9).
    /// </summary>
    public static bool IsValidCameraId(string? cameraId)
    {
        if (string.IsNullOrEmpty(cameraId) || cameraId.Length > MaxCameraIdLength)
        {
            return false;
        }

        if (!IsLowerAlphanumeric(cameraId[0]))
        {
            return false;
        }

        foreach (char c in cameraId)
        {
            if (!IsLowerAlphanumeric(c) && c != '-' && c != '_')
            {
                return false;
            }
        }

        return !IsWindowsDeviceName(cameraId);
    }

    /// <summary>
    /// The names Windows reserves for devices (con, prn, aux, nul, com0-9, lpt0-9): a directory of that
    /// name cannot be used there. Refused on every system, so that an id valid on Linux stays valid when
    /// the recordings are moved to Windows. Ids have no '.', so "nul.txt" cannot be one.
    /// </summary>
    private static bool IsWindowsDeviceName(string id) =>
        id is "con" or "prn" or "aux" or "nul"
        || (id.Length == 4 && (id.StartsWith("com", StringComparison.Ordinal) || id.StartsWith("lpt", StringComparison.Ordinal)) && char.IsAsciiDigit(id[3]));

    public static string For(SegmentId id)
    {
        if (!IsValidCameraId(id.CameraId))
        {
            throw new ArgumentException($"Invalid camera id '{id.CameraId}'.", nameof(id));
        }

        DateTimeOffset utc = id.StartUtc.ToUniversalTime();
        CultureInfo inv = CultureInfo.InvariantCulture;
        return string.Join(
            '/',
            id.CameraId,
            StreamName(id.Stream),
            utc.ToString(DayFormat, inv),
            utc.ToString(HourFormat, inv),
            utc.ToString(FileFormat, inv) + Extension);
    }

    public static bool TryParse(string? relativePath, out SegmentId id)
    {
        id = default;
        if (relativePath is null)
        {
            return false;
        }

        string[] parts = relativePath.Replace('\\', '/').Split('/');
        if (parts.Length != 5 || !IsValidCameraId(parts[0]) || !TryParseStream(parts[1], out StreamRole stream))
        {
            return false;
        }

        string file = parts[4];
        if (!file.EndsWith(Extension, StringComparison.Ordinal))
        {
            return false;
        }

        CultureInfo inv = CultureInfo.InvariantCulture;
        if (!DateTimeOffset.TryParseExact(
                file[..^Extension.Length],
                FileFormat,
                inv,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset start))
        {
            return false;
        }

        // The directories must agree with the file name, or the file was moved by hand.
        if (parts[2] != start.ToString(DayFormat, inv) || parts[3] != start.ToString(HourFormat, inv))
        {
            return false;
        }

        id = new SegmentId(parts[0], stream, start);
        return true;
    }

    private static string StreamName(StreamRole stream) => stream switch
    {
        StreamRole.Main => "main",
        StreamRole.Sub => "sub",
        _ => throw new ArgumentOutOfRangeException(nameof(stream), stream, "Unknown stream role."),
    };

    private static bool TryParseStream(string name, out StreamRole stream)
    {
        switch (name)
        {
            case "main":
                stream = StreamRole.Main;
                return true;
            case "sub":
                stream = StreamRole.Sub;
                return true;
            default:
                stream = default;
                return false;
        }
    }

    private static bool IsLowerAlphanumeric(char c) => c is (>= 'a' and <= 'z') or (>= '0' and <= '9');
}
