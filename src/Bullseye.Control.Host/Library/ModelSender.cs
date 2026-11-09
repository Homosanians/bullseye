using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Analysis;

namespace Bullseye.Control.Host.Library;

/// <summary>
/// Keeps the AI host's cache at the library (1d Task 18b): the control host owns the library's files and sends the AI host,
/// over its link, each model it lacks (by name and SHA-256, from its status), and takes out each one the library no longer has. The AI
/// host reads no folder of this host's and never downloads, so it may run in another container or on another machine. The image's own
/// model is never sent. <see cref="AnalysisConfigurationPusher"/> runs this before each configuration it sends, so a configuration that
/// names a newly installed model finds it there.
/// </summary>
public sealed class ModelSender
{
    private readonly ModelLibrary _library;
    private readonly IAiHost _ai;
    private readonly ILogger _logger;

    public ModelSender(ModelLibrary library, IAiHost ai, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(ai);
        ArgumentNullException.ThrowIfNull(logger);
        _library = library;
        _ai = ai;
        _logger = logger;
    }

    /// <summary>Sends what the AI host lacks and takes out what the library no longer has. Nothing when the AI host is not reached.</summary>
    /// <returns>Whether the AI host's cache changed.</returns>
    /// <exception cref="AiHostUnavailableException">The AI host went away meanwhile.</exception>
    public async Task<bool> SyncAsync(CancellationToken cancellation)
    {
        AiStatusReply? status = await _ai.StatusAsync(cancellation).ConfigureAwait(false);
        if (status is null)
        {
            return false;
        }

        Dictionary<string, string> kept = new(StringComparer.Ordinal);
        foreach (SentModel model in status.SentModels)
        {
            kept[model.Name] = model.Sha256;
        }

        bool changed = false;
        IReadOnlyList<SendItem> wanted = _library.ToSend();
        foreach (SendItem item in wanted)
        {
            if (kept.TryGetValue(item.Name, out string? sha256) && sha256 == item.Sha256)
            {
                continue;
            }

            PutModelReply reply;
            try
            {
                // The size is the file's own: an entry put in the library by hand before it (D2) names none.
                await using FileStream? file = item.Path is null ? null : File.OpenRead(item.Path);
                var first = new ModelPart { EntryJson = item.Entry.ToJsonString(), Size = file?.Length ?? 0 };
                reply = await _ai.PutModelAsync(first, file, cancellation).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Removed meanwhile: the next pass sends what the library has then.
                continue;
            }

            if (reply.Accepted)
            {
                LibraryLog.Sent(_logger, item.Name);
                changed = true;
            }
            else
            {
                LibraryLog.NotTaken(_logger, item.Name, reply.Refused);
            }
        }

        var names = new HashSet<string>(wanted.Select(item => item.Name), StringComparer.Ordinal);
        foreach (string name in kept.Keys.Where(name => !names.Contains(name)))
        {
            if (await _ai.RemoveModelAsync(name, cancellation).ConfigureAwait(false))
            {
                LibraryLog.Taken(_logger, name);
                changed = true;
            }
        }

        return changed;
    }
}
