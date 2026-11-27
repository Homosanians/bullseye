using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>Why a sentence was not read (1g D11), as a search answer says it.</summary>
public static class TextNotRead
{
    /// <summary>The worker that reads it could not be reached, or failed, and no vector of it is kept.</summary>
    public const string WorkerAway = "worker_away";

    /// <summary>
    /// The worker answered, but no text model reads it because none is installed in the model library (or the catalogue has none, and the
    /// AI host said <c>no_model</c>). Installing one is the fix, so it is never said as <see cref="WorkerAway"/>. With one installed, the AI
    /// host's <c>no_model</c> (not sent yet, a failed load, a worker not synced) is <see cref="WorkerAway"/>.
    /// </summary>
    public const string ModelMissing = "model_missing";

    /// <summary>The encoder refused it: empty, or too long.</summary>
    public const string Refused = "refused";
}

/// <summary>The module's text model as the model library holds it: the family its models are listed under, and whether one is installed.</summary>
public sealed record TextModelState(string Family, bool Present);

/// <summary>
/// A sentence as the box read it: its kept vector of each model and version it was read by, and the module's vectors it was not compared
/// with, each with why: <see cref="TextNotRead.WorkerAway"/>, <see cref="TextNotRead.ModelMissing"/>, or <see cref="NotIndexed"/> for a
/// version no text model of the catalogue reads (an older one: a re-index brings its hours to the current one, 1g D18). <see cref="NotRead"/>
/// is null when at least one model read it; <see cref="MissingFamily"/> is the text model's family when it is
/// <see cref="TextNotRead.ModelMissing"/>, null otherwise.
/// </summary>
public sealed record SentenceRead(
    IReadOnlyList<TextVectorCache.KeptTextVector> Vectors,
    IReadOnlyList<(string Model, string ModelVersion, string Why)> Unread,
    string? NotRead,
    string? MissingFamily = null)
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
/// <param name="textModel">
/// The module's text model in the model library (none: not known). A worker that answers without a vector while none is installed reads
/// <see cref="TextNotRead.ModelMissing"/> (it may refuse before it looks for a model: <c>module_off</c>); one that cannot be reached stays
/// <see cref="TextNotRead.WorkerAway"/>, whatever the library holds.
/// </param>
public sealed class SentenceReader(
    string module, TextVectorCache texts, VectorSearch search, Func<IReadOnlyList<(string Model, string ModelVersion)>> textModels, Func<ITier2Runner?> runner,
    Func<TextModelState?>? textModel = null)
{
    /// <summary>The worker's refusal of a sentence it cannot read (no text, or none of a model): the only one that is the sentence's fault.</summary>
    private const string InvalidReason = "invalid";

    /// <summary>The worker's refusal when no text model of that name was sent to it, or it would not load (the AI host's <c>Tier2Reasons.NoModel</c>).</summary>
    private const string NoModelReason = "no_model";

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
            ? new SentenceRead([], unread, read.NotRead ?? TextNotRead.WorkerAway, read.MissingFamily)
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
        // The worker answered at least once (no exception), and the models it said it has none of.
        bool answered = false;
        var noModel = new HashSet<string>(StringComparer.Ordinal);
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

            answered = true;
            if (reply.Refused.Length > 0 || reply.Vector.Count == 0 || reply.Model.Length == 0 || reply.ModelVersion.Length == 0)
            {
                refused |= reply.Refused == InvalidReason;
                if (reply.Refused == NoModelReason)
                {
                    noModel.Add(model);
                }

                continue;
            }

            texts.Put(text, reply.Model, reply.ModelVersion, reply.Vector);
        }

        kept = texts.Kept(text);
        // Asked only once the worker answered without a vector: a worker that cannot be reached is away, whatever the library holds.
        TextModelState? library = answered ? textModel?.Invoke() : null;
        bool notInstalled = library is { Present: false };
        // The AI host's no_model names a missing model only while none is installed (or the catalogue has none): with one installed it
        // is the worker's state (not sent yet after a restart, a load that failed, a worker not synced), so the worker is away.
        bool noModelIsMissing = library is not { Present: true };
        var unread = new List<(string, string, string)>();
        foreach ((string model, string version) in held)
        {
            if (!kept.Any(row => row.Model == model && row.ModelVersion == version))
            {
                unread.Add((model, version, !readable.Contains((model, version)) ? SentenceRead.NotIndexed
                    : (noModelIsMissing && noModel.Contains(model)) || notInstalled ? TextNotRead.ModelMissing
                    : TextNotRead.WorkerAway));
            }
        }

        IReadOnlyList<TextVectorCache.KeptTextVector> vectors = held.Count == 0
            ? kept
            : [.. kept.Where(row => held.Contains((row.Model, row.ModelVersion)))];
        string? notRead = vectors.Count > 0 ? null
            : refused ? TextNotRead.Refused
            : (noModelIsMissing && noModel.Count > 0) || notInstalled ? TextNotRead.ModelMissing
            : TextNotRead.WorkerAway;
        return new SentenceRead(vectors, unread, notRead, notRead == TextNotRead.ModelMissing ? library?.Family : null);
    }
}
