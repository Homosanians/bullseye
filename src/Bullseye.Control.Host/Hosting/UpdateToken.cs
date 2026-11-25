using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The secret that opens <c>GET health/update</c> to the update gate. A new one is made at each start and written to
/// <c>&lt;data&gt;/run/update-token</c>, readable by the control plane's user only, so only a process inside the container can send it.
/// The loopback alone is not enough: with <c>network_mode: host</c> and a reverse proxy on the same machine, outside callers arrive
/// from 127.0.0.1.
/// </summary>
public sealed class UpdateToken
{
    /// <summary>The request header that carries the token.</summary>
    public const string Header = "X-Bullseye-Update-Token";

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly byte[] _bytes;

    public UpdateToken()
    {
        Value = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        _bytes = Encoding.ASCII.GetBytes(Value);
    }

    /// <summary>The token, 64 hex digits.</summary>
    public string Value { get; }

    /// <summary>Where the token is written under a data directory.</summary>
    public static string PathIn(string dataDirectory) => Path.Combine(dataDirectory, "run", "update-token");

    /// <summary>Whether <paramref name="presented"/> is the token, compared in constant time.</summary>
    public bool Matches(string? presented) =>
        presented is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(presented), _bytes);

    /// <summary>Writes the token, replacing the last start's, as a file only this user may read.</summary>
    public void WriteTo(string dataDirectory)
    {
        string path = PathIn(dataDirectory);
        string directory = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(directory))
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(directory);
            }
            else
            {
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        // Made anew, so the mode is this one and not that of a file left by an earlier start.
        File.Delete(path);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnly;
        }

        using var stream = new FileStream(path, options);
        stream.Write(Encoding.ASCII.GetBytes(Value + "\n"));
    }

    /// <summary>The token a running control plane wrote, or null when there is none to read.</summary>
    public static string? ReadFrom(string dataDirectory)
    {
        try
        {
            string text = File.ReadAllText(PathIn(dataDirectory)).Trim();
            return text.Length > 0 ? text : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
