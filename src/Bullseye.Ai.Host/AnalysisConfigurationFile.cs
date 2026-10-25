using Bullseye.Contracts.Ai;
using Google.Protobuf;

namespace Bullseye.Ai.Host;

/// <summary>
/// The last applied configuration, written atomically to <c>&lt;data&gt;/ai/analysis.json</c> so that a restarted host
/// analyses before the control host has called. It holds no secret (no camera address or login ever reaches the AI host),
/// so it is plain JSON in the protobuf mapping. A new file is written beside the old one, flushed and moved over it: a
/// reader sees the old file or the new one, and a crash in between leaves the old one.
/// </summary>
public static class AnalysisConfigurationFile
{
    public const string FileName = "analysis.json";

    private static readonly JsonParser Parser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));

    /// <summary>Where the file is under the data directory.</summary>
    public static string PathIn(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        return Path.Combine(dataDirectory, "ai", FileName);
    }

    /// <summary>The saved configuration, or null when there is none or it cannot be read (the host then starts with nothing to analyse).</summary>
    public static AnalysisConfiguration? Load(string dataDirectory)
    {
        string path = PathIn(dataDirectory);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            return Parser.Parse<AnalysisConfiguration>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidProtocolBufferException)
        {
            return null;
        }
    }

    /// <exception cref="IOException">The file could not be written; the previous one is still there.</exception>
    public static void Save(string dataDirectory, AnalysisConfiguration configuration) => Save(dataDirectory, configuration, beforeMove: null);

    /// <param name="beforeMove">Called with the temporary file once it is written and flushed, before it is moved into place: a test ends the save here, as a crash would.</param>
    internal static void Save(string dataDirectory, AnalysisConfiguration configuration, Action<string>? beforeMove)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string path = PathIn(dataDirectory);
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(JsonFormatter.Default.Format(configuration));
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            beforeMove?.Invoke(temporary);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            // Left behind only by a failure; the next save removes what a crash left.
            File.Delete(temporary);
        }

        foreach (string leftover in Directory.EnumerateFiles(directory, FileName + ".*.tmp"))
        {
            try
            {
                File.Delete(leftover);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // It is in nobody's way.
            }
        }
    }
}
