namespace Bullseye.Diagnostics;

/// <summary>Reads the small text files of the host (<c>/proc</c>, <c>/sys</c>); a missing or unreadable one is just "no reading".</summary>
public static class HostFiles
{
    /// <summary>The text of a file, or null when it is missing or cannot be read.</summary>
    public static string? Read(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
