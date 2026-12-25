using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Library;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Http.Features;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// One model of the library as the page shows it. Codes, never prose: the page says them in its own words.
/// </summary>
/// <param name="Task">What it does: <c>detect</c>, or a module's task.</param>
/// <param name="Module">The module whose manifest lists the task; null when none does.</param>
/// <param name="State"><c>built_in</c>, <c>installed</c>, <c>not_installed</c>, <c>downloading</c> or <c>unconfirmed</c> (a custom model waiting for its confirmation).</param>
/// <param name="Downloadable">The catalogue has a public address for its file; otherwise it comes only as an upload.</param>
/// <param name="Offered"><c>detection.model</c> may name it.</param>
/// <param name="InUse">The detector runs it now: the model the AI host reports, or the one <c>detection.model</c> names while the AI host is not asked.</param>
/// <param name="Done">The bytes downloaded so far, while it downloads.</param>
/// <param name="InferenceMs">The time of one inference on this box, measured while the cameras use it; null otherwise.</param>
/// <param name="NotTakenByAiHost">The AI host did not take the model at its last send; it is sent again after a backoff.</param>
/// <param name="NotLoadedByAiHost"><c>detection.model</c> names it, but the AI host runs another: it refused it, or its file is still on its way.</param>
/// <param name="RefusedByAiHost">Not loaded, and the AI host refused it with its file there: waiting will not load it.</param>
/// <param name="Usage">How it is used (<see cref="ModelUsage"/>): <c>in_use</c>, <c>fallback</c>, <c>when_needed</c> or <c>not_used</c>; a module's model too.</param>
/// <param name="Choice">What "Use this model" writes for a module's fallback: its module's choice setting and the set's name. Null otherwise.</param>
/// <param name="Set">The set it belongs to, for a module with a model choice, installed or not: the page shows a set as one block. Null otherwise.</param>
public sealed record ModelCardModel(
    string Name,
    string Version,
    string Task,
    string? Module,
    string Family,
    long Size,
    string Licence,
    string? LicenceUrl,
    string TrainingData,
    string State,
    bool Custom,
    bool Downloadable,
    bool Offered,
    bool InUse,
    long? Done,
    double? InferenceMs,
    bool NotTakenByAiHost,
    bool NotLoadedByAiHost,
    bool RefusedByAiHost,
    string Usage,
    ModelChoice? Choice,
    ModelSet? Set);

/// <summary>What uses a model: its module's id (null for the detector when no manifest lists it), and who, said for the audit only.</summary>
public sealed record ModelUser(string? Module, string Said);

/// <summary>The library: its models, and the detector families a custom model may be.</summary>
public sealed record ModelLibraryModel(IReadOnlyList<ModelCardModel> Models, IReadOnlyList<string> CustomFamilies);

/// <summary>A custom model to fetch: the link to its file, and the family that says how to read it.</summary>
public sealed record ModelLinkRequest(string? Url, string? Family);

/// <summary>How the download of a link stands.</summary>
/// <param name="State"><c>downloading</c>, <c>done</c> or <c>failed</c>.</param>
/// <param name="Done">The bytes so far.</param>
/// <param name="Total">The file's size, when the source says it.</param>
/// <param name="Reason">Why it failed, as a code (<see cref="LinkEnds"/> or <see cref="LibraryOutcome"/>); null otherwise.</param>
public sealed record ModelLinkModel(string State, long Done, long? Total, string? Reason);

/// <summary>A test of a model on one picture: what it found, as shares of the picture, and how long it took.</summary>
public sealed record ModelTestModel(IReadOnlyList<ModelTestDetection> Detections, double InferenceMs, string Device);

public sealed record ModelTestDetection(string Label, string? SubLabel, double Score, double X, double Y, double Width, double Height);

/// <summary>
/// The model library, for admins only (<see cref="AccessAction.ChangeSystemSettings"/>), every change and every
/// refusal audited:
/// <list type="bullet">
/// <item><c>GET intelligence/models</c>: the catalogue's models and the custom ones, with their state, size and licence;</item>
/// <item><c>POST intelligence/models/{name}/download</c>: downloads a catalogue model from the catalogue's address (never the request's);
/// 202, and <c>GET</c> shows its progress; <c>DELETE intelligence/models/{name}/download</c> stops it;</item>
/// <item><c>PUT intelligence/models/{name}</c>: an upload, the body the file. A catalogue model's must have the catalogue's hash. Another
/// name adds a custom model of the <c>family</c> the query names, which waits for <c>POST intelligence/models/{name}/confirm</c>;</item>
/// <item><c>POST intelligence/models/{name}/link</c>: the same from a link to the file (<see cref="ModelLink"/>); 202, and <c>GET</c> shows how
/// it goes and how it ended; <c>DELETE</c> stops it;</item>
/// <item><c>DELETE intelligence/models/{name}</c>: removes a model; never the image's own, nor one in use: the one <c>detection.model</c>
/// names, a module's model in use or used when needed (<see cref="ModelUsage"/>), refused with its user in plain words;</item>
/// <item><c>POST intelligence/models/{name}/test</c>: runs a model once on a picture, the body its BGR rows, <c>width</c> and
/// <c>height</c> in the query. One test at a time on the AI host: another is answered <c>Busy</c>.</item>
/// </list>
/// </summary>
public static class ModelsApi
{
    public const string BuiltIn = "built_in";
    public const string Installed = "installed";
    public const string NotInstalled = "not_installed";
    public const string Downloading = "downloading";
    public const string Unconfirmed = "unconfirmed";

    /// <summary>What the AI host answers a test while another runs (<c>TestModelReply.refused</c>).</summary>
    public const string Busy = "busy";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("intelligence/models", async (ModelLibrary library, ModelDownloads downloads, SettingsStore settings, IAiHost ai, HttpContext context, CancellationToken cancellation) =>
        {
            AiStatusReply? status = await ai.StatusAsync(cancellation).ConfigureAwait(false);
            return Results.Ok(Build(library, downloads.Progress(), InForce(settings), status, context.RequestServices.GetService<ModuleRegistry>(), NotTaken(context), SettingOf(settings)));
        })
        .WithName("GetModelLibrary").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<ModelLibraryModel>();

        api.MapPost("intelligence/models/{name}/download", (string name, ModelLibrary library, ModelDownloads downloads, HttpContext context) =>
        {
            string shown = Shown(name);
            AuditEntry audit = context.Audit(AuditActions.ModelChanged, $"{UserName(context)} downloaded the model {shown}.", target: shown);
            DownloadStart start = downloads.Start(name, audit);
            if (start == DownloadStart.Started)
            {
                // The admin's action is on record at once; its outcome follows when the download ends.
                context.Record(audit with { Description = $"{UserName(context)} started the download of the model {shown}." });
            }
            else
            {
                context.Record(audit with { Outcome = "refused", Description = $"{UserName(context)} was refused the download of the model {shown}: {start}." });
            }

            return start switch
            {
                DownloadStart.Started or DownloadStart.Running => Results.Accepted(),
                DownloadStart.NotFound => Problems.Missing("The model"),
                DownloadStart.NoSpace => Refused(nameof(LibraryOutcome.NoSpace), StatusCodes.Status507InsufficientStorage),
                _ => Refused(start.ToString()),
            };
        })
        .WithName("DownloadModel").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status507InsufficientStorage);

        api.MapDelete("intelligence/models/{name}/download", (string name, ModelDownloads downloads, HttpContext context) =>
        {
            string shown = Shown(name);
            if (!downloads.Cancel(name))
            {
                Audit(context, $"{UserName(context)} was refused stopping the download of the model {shown}: none runs.", shown, done: false);
                return Problems.Missing("The download");
            }

            Audit(context, $"{UserName(context)} stopped the download of the model {shown}.", shown, done: true);
            return Results.NoContent();
        })
        .WithName("StopModelDownload").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("intelligence/models/{name}/link", (string name, ModelLinkRequest request, ModelDownloads downloads, SettingsStore settings, HttpContext context) =>
        {
            string shown = Shown(name);
            // The link itself is never on record: it can carry a token. Its host is, once the download ends.
            AuditEntry audit = context.Audit(AuditActions.ModelChanged, $"{UserName(context)} started the download of the custom model {shown} from a link.", target: shown);
            IResult Refuse(string reason, int status)
            {
                context.Record(audit with { Outcome = "refused", Description = $"{UserName(context)} was refused the download of the custom model {shown} from a link: {reason}." });
                return Refused(reason, status);
            }

            if (ModelLink.Read(request.Url) is not { } source)
            {
                return Refuse("BadLink", StatusCodes.Status422UnprocessableEntity);
            }

            if (ModelLink.IsOtherFormat(source))
            {
                return Refuse("NotOnnx", StatusCodes.Status422UnprocessableEntity);
            }

            LibraryOutcome outcome = downloads.StartLink(name, request.Family ?? string.Empty, source, InForce(settings), audit);
            if (outcome != LibraryOutcome.Done)
            {
                return Refuse(outcome.ToString(), StatusOf(outcome));
            }

            context.Record(audit);
            return Results.Accepted();
        })
        .WithName("LinkModel").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status507InsufficientStorage);

        api.MapGet("intelligence/models/{name}/link", (string name, ModelDownloads downloads) =>
            downloads.Link(name) is { } link
                ? Results.Ok(new ModelLinkModel(
                    link.Ended switch { null => Downloading, LinkEnds.Done => "done", _ => "failed" },
                    link.Done,
                    link.Total,
                    link.Ended is null or LinkEnds.Done ? null : link.Ended))
                : Problems.Missing("The download"))
        .WithName("GetModelLink").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<ModelLinkModel>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapDelete("intelligence/models/{name}/link", (string name, ModelDownloads downloads, HttpContext context) =>
        {
            string shown = Shown(name);
            if (!downloads.CancelLink(name))
            {
                Audit(context, $"{UserName(context)} was refused stopping the download of the custom model {shown}: none runs.", shown, done: false);
                return Problems.Missing("The download");
            }

            Audit(context, $"{UserName(context)} stopped the download of the custom model {shown}.", shown, done: true);
            return Results.NoContent();
        })
        .WithName("StopModelLink").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPut("intelligence/models/{name}", (string name, string? family, ModelLibrary library, HttpContext context, CancellationToken cancellation) =>
            UploadAsync(name, family, library, context, cancellation))
        .WithName("UploadModel").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<ModelCardModel>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status507InsufficientStorage);

        api.MapPost("intelligence/models/{name}/confirm", (string name, ModelLibrary library, HttpContext context) =>
        {
            string shown = Shown(name);
            LibraryOutcome outcome = library.Confirm(name);
            Audit(
                context,
                outcome == LibraryOutcome.Done ? $"{UserName(context)} added the custom model {shown} to the library." : $"{UserName(context)} was refused confirming the model {shown}: {outcome}.",
                shown,
                outcome == LibraryOutcome.Done);
            return outcome switch
            {
                LibraryOutcome.Done => Results.NoContent(),
                LibraryOutcome.NotFound => Problems.Missing("The model"),
                _ => Refused(outcome.ToString()),
            };
        })
        .WithName("ConfirmModel").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        api.MapDelete("intelligence/models/{name}", (string name, ModelLibrary library, SettingsStore settings, HttpContext context) =>
        {
            string shown = Shown(name);
            // Whatever uses it now stays: the detector in force, a module's model in use, an optional one used when needed.
            ModelUser? usedBy = UsedBy(library.List(), context.RequestServices.GetService<ModuleRegistry>()?.All ?? [], InForce(settings), SettingOf(settings), name);
            LibraryOutcome outcome = usedBy is not null ? LibraryOutcome.Taken : library.Remove(name);
            Audit(
                context,
                outcome == LibraryOutcome.Done ? $"{UserName(context)} removed the model {shown}." : $"{UserName(context)} was refused removing the model {shown}: {(outcome == LibraryOutcome.Taken ? $"in use by {usedBy!.Said}" : outcome.ToString())}.",
                shown,
                outcome == LibraryOutcome.Done);
            return outcome switch
            {
                LibraryOutcome.Done => Results.NoContent(),
                LibraryOutcome.NotFound => Problems.Missing("The model"),
                // Who uses it goes as its module's id, said by the page in its own words; null for the detector with no module.
                LibraryOutcome.Taken => Refused("InUse", usedBy: usedBy!.Module),
                _ => Refused(outcome.ToString()),
            };
        })
        .WithName("RemoveModel").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        api.MapPost("intelligence/models/{name}/test", (string name, int width, int height, ModelLibrary library, IAiHost ai, HttpContext context, CancellationToken cancellation) =>
            TestAsync(name, width, height, library, ai, context, cancellation))
        .WithName("TestModel").WithTags("Intelligence")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<ModelTestModel>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    internal static ModelLibraryModel Build(ModelLibrary library, IReadOnlyDictionary<string, DownloadProgress> downloads, string? inForce, AiStatusReply? status, ModuleRegistry? modules, IReadOnlySet<string>? notTaken = null, Func<string, string?>? setting = null)
    {
        // The module of a task is the one whose manifest lists it: the core names none.
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var module in modules?.All ?? [])
        {
            foreach (string task in module.Models)
            {
                owners.TryAdd(task, module.Id);
            }
        }

        // What runs, not what was asked for: a model the AI host refused keeps the one it had (record truth). A model it
        // names but has not loaded and refused (a first model that never ran) runs nothing; without the AI host, the setting stands.
        string? running = status is null ? inForce
            : status.Model.Length == 0 || (!status.ModelLoaded && RefusalOf(status, status.Model) is not null) ? null
            : status.Model;
        double? speed = null;
        if (status is { ModelLoaded: true } && status.Model == inForce)
        {
            double[] measured = [.. status.Cameras.Where(camera => camera.InferenceMs > 0).Select(camera => camera.InferenceMs)];
            speed = measured.Length > 0 ? measured.Average() : null;
        }

        IReadOnlyList<LibraryEntry> entries = library.List();
        IReadOnlyDictionary<string, ModelRole> roles = ModelUsage.Of(entries, modules?.All ?? [], inForce, setting ?? (_ => null));
        var cards = new List<ModelCardModel>();
        foreach (LibraryEntry entry in entries)
        {
            CatalogueModel model = entry.Model;
            DownloadProgress? progress = downloads.GetValueOrDefault(model.Name);
            string state = model.BuiltIn ? BuiltIn
                : progress is not null ? Downloading
                : !entry.Present ? NotInstalled
                : entry.Confirmed ? Installed
                : Unconfirmed;
            cards.Add(new ModelCardModel(
                model.Name,
                model.Version,
                model.Task,
                owners.GetValueOrDefault(model.Task),
                model.Family,
                model.Size,
                model.Licence,
                model.LicenceUrl,
                model.TrainingData,
                state,
                entry.Custom,
                model.Source is not null,
                entry.Offered,
                model.Name == running,
                progress?.Done,
                model.Name == inForce ? speed : null,
                notTaken?.Contains(model.Name) == true,
                model.Name == inForce && running != inForce,
                model.Name == inForce && running != inForce && status is not null && RefusalOf(status, model.Name) is not null
                    && (model.BuiltIn || status.SentModels.Any(sent => sent.Name == model.Name && sent.Sha256 == model.Sha256)),
                roles.TryGetValue(model.Name, out ModelRole? role) ? role.Usage : ModelUsage.NotUsed,
                role?.Choice,
                role?.Set));
        }

        return new ModelLibraryModel(cards, library.CustomFamilies());
    }

    /// <summary>Why the AI host refused the model, as its status says; null when it names no refusal.</summary>
    private static string? RefusalOf(AiStatusReply status, string name) =>
        status.Models.FirstOrDefault(model => model.Name == name) is { Refused.Length: > 0 } refused ? refused.Refused : null;

    private static async Task<IResult> UploadAsync(string name, string? family, ModelLibrary library, HttpContext context, CancellationToken cancellation)
    {
        string shown = Shown(name);
        bool catalogue = library.Catalogue.Find(name) is not null;
        string what = catalogue
            ? $"uploaded the model {shown}"
            : string.IsNullOrEmpty(family)
                ? $"uploaded a custom model {shown}"
                : $"uploaded the custom model {shown} of the family {Shown(family)}, to be confirmed after its test";
        IResult Refuse(LibraryOutcome outcome, int status)
        {
            Audit(context, $"{UserName(context)} was refused: {what}: {Said(outcome)}.", shown, done: false);
            return outcome == LibraryOutcome.NotFound ? Problems.Missing("The model") : Refused(outcome.ToString(), status);
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = ModelLimits.MaxFileBytes;
        }

        if (context.Request.ContentLength is > ModelLimits.MaxFileBytes)
        {
            return Refuse(LibraryOutcome.TooLarge, StatusCodes.Status413PayloadTooLarge);
        }

        if (!library.HasRoomFor(context.Request.ContentLength ?? library.Catalogue.Find(name)?.Size ?? 0))
        {
            return Refuse(LibraryOutcome.NoSpace, StatusCodes.Status507InsufficientStorage);
        }

        LibraryOutcome outcome;
        try
        {
            if (catalogue)
            {
                outcome = await library.InstallAsync(name, context.Request.Body, progress: null, cancellation).ConfigureAwait(false);
            }
            else if (string.IsNullOrEmpty(family))
            {
                // A name the catalogue does not have is a custom model: its family says how to read it, and the admin confirms it after a test.
                outcome = ModelLimits.IsName(name) ? LibraryOutcome.BadFamily : LibraryOutcome.BadName;
            }
            else
            {
                (outcome, _) = await library.AddCustomAsync(name, family, context.Request.Body, cancellation, InForce(context.RequestServices.GetRequiredService<SettingsStore>())).ConfigureAwait(false);
            }
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            // The server's own limit, met mid-read: the part written is deleted by the library.
            return Refuse(LibraryOutcome.TooLarge, StatusCodes.Status413PayloadTooLarge);
        }
        catch (Exception error) when (error is BadHttpRequestException
            || (error is OperationCanceledException or IOException && context.RequestAborted.IsCancellationRequested))
        {
            // The client went away, or sent a body that ended early: nothing is kept.
            Audit(context, $"{UserName(context)} was refused: {what}: the upload was cut off.", shown, done: false);
            return Refused("CutOff", StatusCodes.Status400BadRequest);
        }

        if (outcome != LibraryOutcome.Done)
        {
            return Refuse(outcome, StatusOf(outcome));
        }

        Audit(context, $"{UserName(context)} {what}.", shown, done: true);
        SettingsStore store = context.RequestServices.GetRequiredService<SettingsStore>();
        ModelLibraryModel built = Build(library, new Dictionary<string, DownloadProgress>(), InForce(store), null, context.RequestServices.GetService<ModuleRegistry>(), NotTaken(context), SettingOf(store));
        return Results.Ok(built.Models.First(card => card.Name == name));
    }

    private static async Task<IResult> TestAsync(string name, int width, int height, ModelLibrary library, IAiHost ai, HttpContext context, CancellationToken cancellation)
    {
        string shown = Shown(name);
        IResult Refuse(string why, IResult answer)
        {
            Audit(context, $"{UserName(context)} was refused a test of the model {shown} on a picture: {why}.", shown, done: false);
            return answer;
        }

        if (library.Find(name) is not { } entry)
        {
            return Refuse("no such model", Problems.Missing("The model"));
        }

        if (!entry.Present || entry.Model.Task != ModelCatalogue.DetectTask)
        {
            return Refuse("it is not an installed detector", Refused(nameof(LibraryOutcome.NotFound)));
        }

        long expected = (long)width * height * 3;
        if (width <= 0 || height <= 0 || Math.Max(width, height) > ModelLimits.MaxTestSide || (long)width * height > ModelLimits.MaxTestPixels)
        {
            return Refuse("the picture is too large", Problems.Invalid(new FieldError("width", $"The picture must be at most {ModelLimits.MaxTestSide} pixels on its long side.")));
        }

        IResult WrongBody() => Refuse("the picture's rows are not its size", Problems.Invalid(new FieldError("body", "The picture's rows must be width × height × 3 bytes of BGR.")));
        if (context.Request.ContentLength is { } length && length != expected)
        {
            return WrongBody();
        }

        byte[] pixels = new byte[expected];
        int read = 0;
        try
        {
            while (read < pixels.Length)
            {
                int got = await context.Request.Body.ReadAsync(pixels.AsMemory(read), cancellation).ConfigureAwait(false);
                if (got == 0)
                {
                    break;
                }

                read += got;
            }

            if (read != pixels.Length || await context.Request.Body.ReadAsync(new byte[1], cancellation).ConfigureAwait(false) != 0)
            {
                return WrongBody();
            }
        }
        catch (Exception error) when (error is BadHttpRequestException or IOException or OperationCanceledException)
        {
            return Refuse("the picture was cut off", Problems.Invalid(new FieldError("body", "The picture was cut off.")));
        }

        TestModelReply reply;
        try
        {
            // A model the AI host does not keep (nothing names it yet) goes out now, before its test, through the one sender.
            if (context.RequestServices.GetService<ModelSender>() is { } sender)
            {
                await sender.SyncAsync(alsoNeeded: name, cancellation).ConfigureAwait(false);
            }

            reply = await ai.TestModelAsync(
                new TestModelRequest { Name = name, Width = width, Height = height, Bgr = Google.Protobuf.ByteString.CopyFrom(pixels) },
                cancellation).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException)
        {
            return Refuse(
                "the AI host does not answer",
                Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.AiUnavailable, "The AI host does not answer", "A test runs on the AI host, which runs while a camera uses the detector."));
        }

        if (reply.Refused == Busy)
        {
            return Refuse("another test runs", Refused("Busy"));
        }

        if (reply.Refused.Length > 0)
        {
            return Refuse("it did not run", Refused("NotRun"));
        }

        Audit(context, $"{UserName(context)} tested the model {shown} on a picture.", shown, done: true);
        return Results.Ok(new ModelTestModel(
            [.. reply.Detections.Select(found => new ModelTestDetection(found.Label, found.SubLabel.Length > 0 ? found.SubLabel : null, found.Score, found.X, found.Y, found.Width, found.Height))],
            reply.InferenceMs,
            reply.Device));
    }

    /// <summary>The model <c>detection.model</c> names now, as the settings resolve it.</summary>
    private static string? InForce(SettingsStore settings) => settings.Snapshot().ResolveGlobal().Settings.DetectionModel;

    /// <summary>A setting's global value by its path, as text: a module's model choice is read through it, never by name.</summary>
    internal static Func<string, string?> SettingOf(SettingsStore settings)
    {
        Domain.Settings.EffectiveSettings global = settings.Snapshot().ResolveGlobal().Settings;
        return path => Domain.Settings.SettingsCodec.IsSetting(path) ? Domain.Settings.SettingsCodec.ValueOf(global, path) as string : null;
    }

    private static IReadOnlySet<string>? NotTaken(HttpContext context) => context.RequestServices.GetService<ModelSender>()?.NotTaken;

    /// <summary>
    /// A name or family from the request as the audit may show it: a usable name as it is, anything else replaced, so no text a client
    /// chose goes into the log as it came.
    /// </summary>
    internal static string Shown(string? value) => ModelLimits.IsName(value) ? value! : "(a name that cannot be used)";

    private static void Audit(HttpContext context, string description, string target, bool done) =>
        context.Record(context.Audit(AuditActions.ModelChanged, description, outcome: done ? "done" : "refused", target: target));

    internal static IResult Refused(string reason, int status = StatusCodes.Status409Conflict, string? usedBy = null)
    {
        var extensions = new Dictionary<string, object?> { ["reason"] = reason };
        if (reason == "InUse")
        {
            extensions["usedBy"] = usedBy;
        }

        return Problems.Of(status, Problems.ModelLibrary, "The model library did not do that", extensions: extensions);
    }

    /// <summary>
    /// What uses the model now (<see cref="ModelUsage"/>: in use, or used when needed); null when nothing does, so it may be removed.
    /// </summary>
    internal static ModelUser? UsedBy(IReadOnlyList<LibraryEntry> entries, IEnumerable<Domain.Modules.ModuleManifest> modules, string? inForce, Func<string, string?> setting, string name)
    {
        Domain.Modules.ModuleManifest[] all = [.. modules];
        IReadOnlyDictionary<string, ModelRole> roles = ModelUsage.Of(entries, all, inForce, setting);
        if (!roles.TryGetValue(name, out ModelRole? role) || role.Usage is not (ModelUsage.InUse or ModelUsage.WhenNeeded))
        {
            return null;
        }

        string task = entries.First(entry => entry.Model.Name == name).Model.Task;
        Domain.Modules.ModuleManifest? owner = all.FirstOrDefault(module => module.Models.Contains(task, StringComparer.Ordinal));
        return new ModelUser(owner?.Id, owner?.Name ?? "the detector");
    }

    private static int StatusOf(LibraryOutcome outcome) => outcome switch
    {
        LibraryOutcome.TooLarge => StatusCodes.Status413PayloadTooLarge,
        LibraryOutcome.HashDiffers or LibraryOutcome.BadName or LibraryOutcome.BadFamily => StatusCodes.Status422UnprocessableEntity,
        LibraryOutcome.NoSpace => StatusCodes.Status507InsufficientStorage,
        _ => StatusCodes.Status409Conflict,
    };

    private static string Said(LibraryOutcome outcome) => outcome switch
    {
        LibraryOutcome.HashDiffers => "the file differs from the catalogue's and was deleted",
        LibraryOutcome.TooLarge => "the file is too large and was deleted",
        LibraryOutcome.BadFamily => "no family that can be used was named",
        LibraryOutcome.BadName => "the name cannot be used",
        LibraryOutcome.Taken => "the name is taken",
        LibraryOutcome.NoSpace => "the disk has no room for it",
        _ => outcome.ToString(),
    };

    private static string UserName(HttpContext context) => context.SignedInUser()?.Name ?? "An admin";
}
