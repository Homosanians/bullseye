using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>Why a sentence was not read (1g D11), as a search answer says it.</summary>
public static class TextNotRead
{
    /// <summary>The worker that reads it is away, or runs no model for it, and the box keeps no vector of it.</summary>
    public const string WorkerAway = "worker_away";

    /// <summary>The encoder refused it: empty, or too long.</summary>
    public const string Refused = "refused";
}

/// <summary>
/// A sentence as the box read it: its kept vector of each model and version it was read by, and the module's vectors it was not compared
/// with, each with why: <see cref="TextNotRead.WorkerAway"/>, or <see cref="NotIndexed"/> for a version no text model of the catalogue reads
/// (an older one: a re-index brings its hours to the current one, 1g D18). <see cref="NotRead"/> is null when at least one model read it.
/// </summary>
public sealed record SentenceRead(
    IReadOnlyList<TextVectorCache.KeptTextVector> Vectors,
    IReadOnlyList<(string Model, string ModelVersion, string Why)> Unread,
    string? NotRead)
{
    /// <summary>Hours whose vectors the sentence's models cannot be compared with: of a model version the catalogue no longer reads.</summary>
    public const string NotIndexed = "not_indexed";
}

/// <summary>
/// Reads a sentence through the worker (1g D11, <c>EmbedText</c>), once per embedding model, and keeps its vectors in
/// <see cref="TextVectorCache"/>: for the ranked search's <c>text</c>, and for a filter's <c>describes</c> when it is saved, so a saved filter
/// never needs the worker again. The models asked are those of the module's vectors (<see cref="VectorSearch.Pairs"/>) and the catalogue's
/// text models; a model whose vector is kept already is not asked again. A worker that is away answers nothing and is no error.
/// </summary>
/// <param name="module">The module whose image vectors a sentence is compared with, by its manifest id (core code never names one).</param>
/// <param name="textModels">The catalogue's text models by their <c>embedModel</c> and version (<see cref="Library.ModelCatalogue.TextModels"/>).</param>
/// <param name="runner">The worker's link, asked when a sentence is read (none: every sentence not kept is unread).</param>
public sealed class SentenceReader(
    string module, TextVectorCache texts, VectorSearch search, Func<IReadOnlyList<(string Model, string ModelVersion)>> textModels, Func<ITier2Runner?> runner)
{
    /// <summary>The worker's refusal of a sentence it cannot read (no text, or none of a model): the only one that is the sentence's fault.</summary>
    private const string InvalidReason = "invalid";

    /// <summary>The module whose vectors these are.</summary>
    public string Module { get; } = string.IsNullOrEmpty(module) ? throw new ArgumentException("A module id is needed.", nameof(module)) : module;

    /// <summary>The model and version a sentence is read with now; null when the box has none.</summary>
    public (string Model, string ModelVersion)? ModelInUse() => textModels() is [var first, ..] ? first : null;

    /// <summary>The box's one, from its services; null when no module reads sentences.</summary>
    public static SentenceReader? From(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService(typeof(IReadOnlyList<SentenceReader>)) is IReadOnlyList<SentenceReader> { Count: > 0 } all ? all[0] : null;
    }

    /// <summary>
    /// The sentence as a ranked search reads it: by the one model that answers, the first in use with a vector of it. Two models' cosines
    /// are not alike, so every other model's hours read <see cref="SentenceRead.NotIndexed"/>, whether a vector of the sentence is kept for
    /// it or not, and when only such vectors are kept the sentence was not read. A saved filter's <c>describes</c> keeps <see cref="ReadAsync"/>.
    /// </summary>
    public async Task<SentenceRead> ReadForSearchAsync(string text, CancellationToken cancellation)
    {
        SentenceRead read = await ReadAsync(text, cancellation).ConfigureAwait(false);
        IReadOnlyList<(string Model, string ModelVersion)> inUse = textModels();
        TextVectorCache.KeptTextVector? answering = inUse
            .Select(pair => read.Vectors.FirstOrDefault(row => row.Model == pair.Model && row.ModelVersion == pair.ModelVersion))
            .FirstOrDefault(row => row is not null);
        (string Model, string ModelVersion)? reader = answering is not null ? (answering.Model, answering.ModelVersion) : inUse.Count > 0 ? inUse[0] : null;
        List<(string Model, string ModelVersion, string Why)> unread =
        [
            .. read.Unread.Select(pair => (pair.Model, pair.ModelVersion, (pair.Model, pair.ModelVersion) == reader ? pair.Why : SentenceRead.NotIndexed)),
            .. read.Vectors.Where(row => row != answering).Select(row => (row.Model, row.ModelVersion, SentenceRead.NotIndexed)),
        ];
        return answering is null
            ? new SentenceRead([], unread, read.NotRead ?? TextNotRead.WorkerAway)
            : new SentenceRead([answering], unread, null);
    }

    /// <summary>The sentence read: through the worker for every model whose vector of it is not kept yet.</summary>
    public async Task<SentenceRead> ReadAsync(string text, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Trim().Length == 0 || text.Length > Domain.Filters.DescribesCondition.MaxLength)
        {
            return new SentenceRead([], [], TextNotRead.Refused);
        }

        IReadOnlyList<(string Model, string ModelVersion)> held = search.Pairs();
        IReadOnlyList<(string Model, string ModelVersion)> readable = textModels();
        IReadOnlyList<TextVectorCache.KeptTextVector> kept = texts.Kept(text);
        bool refused = false;
        // A model is asked when a version of it the catalogue reads has no kept vector of the sentence; an older version the module still
        // holds cannot be read by asking (the worker runs the catalogue's).
        foreach (string model in readable.Where(pair => !kept.Any(row => row.Model == pair.Model && row.ModelVersion == pair.ModelVersion))
            .Select(pair => pair.Model).Distinct(StringComparer.Ordinal))
        {
            if (runner() is not { } worker)
            {
                continue;
            }

            TextEmbedReply reply;
            try
            {
                reply = await worker.EmbedTextAsync(new TextEmbedRequest { Text = text, Model = model }, cancellation).ConfigureAwait(false);
            }
            catch (AiHostUnavailableException)
            {
                break;
            }

            if (reply.Refused.Length > 0 || reply.Vector.Count == 0 || reply.Model.Length == 0 || reply.ModelVersion.Length == 0)
            {
                refused |= reply.Refused == InvalidReason;
                continue;
            }

            texts.Put(text, reply.Model, reply.ModelVersion, reply.Vector);
        }

        kept = texts.Kept(text);
        var unread = new List<(string, string, string)>();
        foreach ((string model, string version) in held)
        {
            if (!kept.Any(row => row.Model == model && row.ModelVersion == version))
            {
                unread.Add((model, version, readable.Contains((model, version)) ? TextNotRead.WorkerAway : SentenceRead.NotIndexed));
            }
        }

        IReadOnlyList<TextVectorCache.KeptTextVector> vectors = held.Count == 0
            ? kept
            : [.. kept.Where(row => held.Contains((row.Model, row.ModelVersion)))];
        string? notRead = vectors.Count > 0 ? null : refused ? TextNotRead.Refused : TextNotRead.WorkerAway;
        return new SentenceRead(vectors, unread, notRead);
    }
}
