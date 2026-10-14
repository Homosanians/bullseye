using System.Text.Json;
using Bullseye.Media.Domain;
using Bullseye.Media.Retention;
using Bullseye.Security;

namespace Bullseye.Media.Host;

/// <summary>
/// The configuration the media core runs, kept so that after a restart it records before the control plane has
/// connected, or without it (decision D4). The file holds camera passwords and addresses, so it is sealed whole with the
/// media core's own key under <see cref="SecretPurposes.AppliedConfiguration"/>. A file that does not open, or that opens
/// and cannot be run, is treated as absent and said so; the control plane's next push replaces it.
/// <para>
/// Saving writes a new file beside the old one, flushes it to the disk and moves it over the old one, so a kill or a
/// power cut in between leaves one of the two whole. Not safe for two savers at once: the caller keeps saves apart.
/// </para>
/// </summary>
public sealed class AppliedConfigurationFile
{
    public const string FileName = "media-config.bin";

    private static readonly JsonSerializerOptions Json = new() { RespectRequiredConstructorParameters = true };

    private readonly string _path;
    private readonly SecretBox _box;

    /// <param name="path">The file; its directory is made when it is missing.</param>
    /// <param name="box">The media core's box, made with <see cref="SecretPurposes.AppliedConfiguration"/>.</param>
    public AppliedConfigurationFile(string path, SecretBox box)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(box);
        _path = Path.GetFullPath(path);
        _box = box;
    }

    public string FilePath => _path;

    /// <exception cref="IOException">The file could not be written; the one before, if any, is as it was.</exception>
    /// <exception cref="UnauthorizedAccessException">The same.</exception>
    public void Save(CoreConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var model = new Model(
            configuration.Version,
            configuration.SegmentLength.Ticks,
            configuration.GopCacheBytes,
            configuration.WriteQueueBudgetBytes,
            configuration.SlowDiskPriority,
            configuration.SpaceLimitPercent,
            configuration.SpaceLimitBytes,
            configuration.GlobalRetention,
            [.. configuration.Cameras.Select(camera => new CameraModel(
                camera.Id,
                camera.UserName,
                camera.Password,
                [.. camera.Streams.Select(stream => new StreamModel(stream.Role, stream.Address.OriginalString, stream.SilenceTimeout.Ticks, stream.Recorded))],
                camera.Retention))]);
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(model, Json);
        byte[] sealedBytes;
        try
        {
            sealedBytes = _box.Seal(plain, []);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temporary = _path + ".new";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(sealedBytes);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, _path, overwrite: true);
    }

    /// <summary>The configuration saved last; null when there is none or it cannot be used. Never throws.</summary>
    public CoreConfiguration? Load() => Load(out _);

    /// <summary>
    /// The configuration saved last; null when there is none (<paramref name="unreadable"/> false) or when the file is there
    /// and cannot be used (true): another key, damaged, cut short, or a configuration the core would refuse whole.
    /// </summary>
    public CoreConfiguration? Load(out bool unreadable)
    {
        unreadable = false;
        byte[]? plain = null;
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            plain = _box.Open(File.ReadAllBytes(_path), []);
            if (JsonSerializer.Deserialize<Model>(plain, Json) is { } model && ToCore(model) is { } configuration && CoreRules.ProblemOf(configuration) is null)
            {
                return configuration;
            }
        }
        catch (Exception error) when (error is SecretBoxException or JsonException or IOException or UnauthorizedAccessException or UriFormatException or ArgumentException or OverflowException or NotSupportedException)
        {
            // Below: what cannot be used is not there.
        }
        finally
        {
            if (plain is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
            }
        }

        unreadable = true;
        return null;
    }

    private static CoreConfiguration? ToCore(Model model)
    {
        if (model.Cameras is null || model.GlobalRetention is null || model.Cameras.Exists(camera => camera?.Streams is null || camera.Retention is null || camera.Id is null || camera.Streams.Exists(stream => stream?.Address is null)))
        {
            return null;
        }

        return new CoreConfiguration(
            model.Version,
            TimeSpan.FromTicks(model.SegmentTicks),
            model.GopCacheBytes,
            model.WriteQueueBudgetBytes,
            model.SlowDiskPriority,
            model.SpaceLimitPercent,
            model.SpaceLimitBytes,
            model.GlobalRetention,
            [.. model.Cameras.Select(camera => new CoreCamera(
                camera.Id,
                camera.UserName,
                camera.Password,
                [.. camera.Streams.Select(stream => new CoreStream(stream.Role, new Uri(stream.Address, UriKind.Absolute), TimeSpan.FromTicks(stream.SilenceTicks), stream.Recorded))],
                camera.Retention))]);
    }

    private sealed record Model(
        long Version,
        long SegmentTicks,
        long GopCacheBytes,
        long? WriteQueueBudgetBytes,
        WriteQueuePriority SlowDiskPriority,
        double SpaceLimitPercent,
        long? SpaceLimitBytes,
        CameraRetention GlobalRetention,
        List<CameraModel> Cameras);

    private sealed record CameraModel(string Id, string? UserName, string? Password, List<StreamModel> Streams, CameraRetention Retention);

    private sealed record StreamModel(StreamRole Role, string Address, long SilenceTicks, bool Recorded);
}
