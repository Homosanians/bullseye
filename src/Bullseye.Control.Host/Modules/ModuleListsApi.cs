using System.Globalization;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Control.Host.Modules;

/// <summary>A list or an identity, by id and name.</summary>
public sealed record ModuleNamedRef(string Id, string Name);

/// <summary>
/// A list of a module ("Blacklist", "VIP", "Staff"). <paramref name="RuleId"/> is the filter born with it that alerts for it (Q1, decisions
/// 76 and 79; 1f Task 14): its one condition is the list's list_match, and its creator's subscription is on. Null for a list made before.
/// </summary>
public sealed record ModuleListModel(string Id, string Name, int MemberCount, string? RuleId);

/// <summary>The lists of a module, by name.</summary>
public sealed record ModuleListsResponse(IReadOnlyList<ModuleListModel> Items);

/// <summary>A list's new name.</summary>
public sealed record SaveModuleListRequest(string? Name);

/// <summary>An identity on a list: its name (null when it has none) and the texts it is known by.</summary>
public sealed record ModuleListMemberModel(string IdentityId, string? Name, IReadOnlyList<string> Texts);

/// <summary>The members of a list, oldest first.</summary>
public sealed record ModuleListMembersResponse(IReadOnlyList<ModuleListMemberModel> Items);

/// <summary>
/// Puts on a list the identity of a read (<paramref name="ReadId"/>), or the one known by a text (<paramref name="Text"/>, with a name for
/// a new one): the identity whose text folds to the same is found, or one is made (1f D13).
/// </summary>
public sealed record AddModuleListMemberRequest(string? ReadId, string? Text, [property: JsonPropertyName("vehicleName")] string? IdentityName);

/// <summary>
/// An identity of a module (a known vehicle): its name, its texts and the lists it is on. An identity made from a read without a name is
/// shown by its first text.
/// </summary>
public sealed record ModuleIdentityModel(string Id, string Name, IReadOnlyList<string> Texts, IReadOnlyList<ModuleNamedRef> Lists);

/// <summary>The identities of a module, oldest first.</summary>
public sealed record ModuleIdentitiesResponse(IReadOnlyList<ModuleIdentityModel> Items);

/// <summary>An identity's name and texts, all of them: texts left out are taken off it.</summary>
public sealed record SaveModuleIdentityRequest(string? Name, IReadOnlyList<string>? Texts);

/// <summary>
/// One read of a module with text (1f D11): a track's best read. <paramref name="CropKept"/> and <paramref name="ContextKept"/> say whether its
/// pictures are on the disk: a crop taken by the cap, or a context picture only the job's best read kept, is false, and its URL answers 404.
/// <paramref name="Low"/> is the ingest's mark of a read below the module's confidence setting (kept, never alerts; 1f D10). With a text
/// asked for, <paramref name="Match"/> says how the read matched it: <c>exact</c> as written, <c>similar</c> only with characters an OCR
/// confuses folded alike (Q4), <c>near</c> one character off it or (from four characters) off a part of the read, <c>part</c> holding it from
/// three characters on (2026-11-17); where a part or a near part sits in <paramref name="Part"/>; null without a text. <paramref name="Format"/> is the format the module
/// fitted the text to, <c>unknown</c> when it fitted none, and <paramref name="Country"/> that format's country (ISO 3166-1 alpha-2); both
/// null for a read stored before formats (add-only, 2026-11-10). <paramref name="Script"/> is its format's script when not Latin, so the
/// text, kept as the reader gave it, is shown in it (add-only, 2026-11-15).
/// </summary>
public sealed record ModuleReadModel(
    string Id,
    string ObjectId,
    string Camera,
    DateTimeOffset At,
    string Text,
    double Confidence,
    IReadOnlyList<ModuleNamedRef> Lists,
    ModuleNamedRef? Vehicle,
    string CropUrl,
    string ContextUrl,
    bool CropKept,
    bool ContextKept,
    bool Low,
    string? Match,
    string? Format = null,
    string? Country = null,
    string? Script = null,
    ModuleTextPart? Part = null);

/// <summary>Where a search's text sits in a read found as a part of it: its first character and its length, in the text as read.</summary>
public sealed record ModuleTextPart(int Start, int Length);

/// <summary>A page of reads, newest first; <paramref name="Next"/> is the cursor of the next page, null on the last.</summary>
public sealed record ModuleReadsPage(IReadOnlyList<ModuleReadModel> Items, string? Next);

/// <summary>
/// The lists API of every module whose manifest declares identities (1f Task 13; D13, Q1, Q4), under the module's own API
/// prefix, so the core names no module and faces (1h) reuse it:
/// <list type="bullet">
/// <item><c>lists</c>: its lists and their members. Writes need the module's feature at manage (its manifest's <c>userAccess</c>;
/// permissions layer 1), or are an admin's (<see cref="AccessAction.ChangeSystemSettings"/>) for a module that declares none; reads need
/// the feature at view. Writes are gated by
/// <see cref="ModuleGate"/> while the module is off, and audited; a name is unique within the module (422 at <c>name</c>).</item>
/// <item>The identity route its manifest names (<c>identities.route</c>): its identities, each with its texts.</item>
/// <item>With tier-2 text, <c>reads</c>: its tracks' best reads on the cameras whose recordings the user may see, and each read's
/// pictures (<c>crop</c>, <c>context</c>), checked against the read's camera. <c>object</c> (add-only, 1f Task 18; up to
/// <see cref="MaxObjects"/>) asks the best reads of those tracks alone: what Search's results and the feed's rows show of their read.</item>
/// </list>
/// Lists and identities (every member's text) are read by admins and by users who may see every camera's recordings; a camera-scoped user gets none, only their cameras' reads with the names of the lists they matched. A read's text, and an identity's, never reaches a log line or
/// an audit row unredacted (<see cref="EnrichmentText.Redact"/>). A list entry may carry <c>?</c> for a character no camera reads (Q4); a read
/// is on a list when one of its identity's texts matches it on the folded forms.
/// </summary>
public static class ModuleListsApi
{
    /// <summary>The longest name of a list or an identity.</summary>
    public const int MaxNameLength = 64;

    /// <summary>The most tracks one <c>reads?object=</c> asks for: a page of results.</summary>
    public const int MaxObjects = 200;

    /// <summary>The reads of one page: as many as the feed's.</summary>
    public const int PageSize = FeedApi.DefaultLimit;

    private const int MaxBodyBytes = 16 * 1024;
    private const string ApiRoot = "/api/v1/";

    public static void Map(RouteGroupBuilder api, ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(registry);
        foreach (ModuleManifest module in registry.All.Where(module => module.Identities is not null))
        {
            if (!module.ApiPrefix.StartsWith(ApiRoot, StringComparison.Ordinal))
            {
                continue;
            }

            MapModule(api.MapGroup(module.ApiPrefix[ApiRoot.Length..]).WithTags(module.Name), module);
        }
    }

    private static void MapModule(RouteGroupBuilder group, ModuleManifest module)
    {
        ModuleIdentities identities = module.Identities!;
        string name = char.ToUpperInvariant(module.Id[0]) + module.Id[1..];
        string route = identities.Route;
        string noun = char.ToUpperInvariant(route[0]) + route[1..].Replace("-", string.Empty, StringComparison.Ordinal);
        UserFeature? feature = module.UserAccess?.ToFeature();

        group.MapGet("lists", (HttpContext context, ListStore lists) => Results.Ok(new ModuleListsResponse(
                Readable(context, feature) ? [.. lists.List(module.Id).Select(list => ListModel(lists, list))] : [])))
            .WithName($"Get{name}Lists").Reading(feature)
            .Produces<ModuleListsResponse>();

        group.MapPost("lists", (HttpContext context, ListStore lists) => CreateList(context, module, lists))
            .WithName($"Create{name}List").Changing(feature).TakesJson<SaveModuleListRequest>()
            .Produces<ModuleListModel>(StatusCodes.Status201Created).Writes();

        group.MapPut("lists/{id}", (string id, HttpContext context, ListStore lists) => RenameList(context, module, lists, id))
            .WithName($"Save{name}List").Changing(feature).TakesJson<SaveModuleListRequest>()
            .Produces<ModuleListModel>().ProducesProblem(StatusCodes.Status404NotFound).Writes();

        group.MapDelete("lists/{id}", (string id, HttpContext context, ListStore lists) => DeleteList(context, module, lists, id))
            .WithName($"Delete{name}List").Changing(feature)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("lists/{id}/members", (string id, HttpContext context, ListStore lists, IdentityStore people) =>
            {
                return Readable(context, feature) && lists.Get(id) is { } list && list.Module == module.Id
                    ? Results.Ok(new ModuleListMembersResponse([.. lists.Members(id).Select(member => people.Get(member.IdentityId)).OfType<Identity>()
                        .Select(identity => new ModuleListMemberModel(identity.Id, identity.Name, Texts(people, identity.Id)))]))
                    : Problems.Missing("The list");
            })
            .WithName($"Get{name}ListMembers").Reading(feature)
            .Produces<ModuleListMembersResponse>().ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("lists/{id}/members", (string id, HttpContext context, ListStore lists, IdentityStore people, TextReadStore reads) =>
                AddMember(context, module, lists, people, reads, id))
            .WithName($"Add{name}ListMember").Changing(feature).TakesJson<AddModuleListMemberRequest>()
            .Produces<ModuleListMemberModel>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status404NotFound).Writes();

        group.MapDelete("lists/{id}/members/{identityId}", (string id, string identityId, HttpContext context, ListStore lists, IdentityStore people) =>
            {
                if (lists.Get(id) is not { } list || list.Module != module.Id || !lists.RemoveMember(id, identityId))
                {
                    return Problems.Missing("The member");
                }

                context.Record(AuditActions.ListChanged, $"{Typed(User(context))} took {Shown(people, identityId)} off the list {Typed(list.Name)} of {Typed(module.Name)}.");
                return Results.NoContent();
            })
            .WithName($"Remove{name}ListMember").Changing(feature)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet(route, (HttpContext context, IdentityStore people, ListStore lists) => Results.Ok(new ModuleIdentitiesResponse(
                Readable(context, feature) ? [.. people.List(module.Id, identities.Kind).Select(identity => IdentityModel(people, lists, identity))] : [])))
            .WithName($"Get{name}{noun}").Reading(feature)
            .Produces<ModuleIdentitiesResponse>();

        group.MapPost(route, (HttpContext context, IdentityStore people, ListStore lists) => SaveIdentity(context, module, people, lists, null))
            .WithName($"Create{name}{noun}").Changing(feature).TakesJson<SaveModuleIdentityRequest>()
            .Produces<ModuleIdentityModel>(StatusCodes.Status201Created).Writes();

        group.MapPut(route + "/{id}", (string id, HttpContext context, IdentityStore people, ListStore lists) => SaveIdentity(context, module, people, lists, id))
            .WithName($"Save{name}{noun}").Changing(feature).TakesJson<SaveModuleIdentityRequest>()
            .Produces<ModuleIdentityModel>().ProducesProblem(StatusCodes.Status404NotFound).Writes();

        group.MapDelete(route + "/{id}", (string id, HttpContext context, IdentityStore people) =>
            {
                if (people.Get(id) is not { } identity || identity.Module != module.Id || identity.Kind != identities.Kind)
                {
                    return Problems.Missing("The identity");
                }

                string shown = Shown(people, id);
                if (!people.Delete(id))
                {
                    return Problems.Missing("The identity");
                }

                context.Record(AuditActions.IdentityChanged, $"{Typed(User(context))} deleted {shown} of {Typed(module.Name)}, with its lists' entries.");
                return Results.NoContent();
            })
            .WithName($"Delete{name}{noun}").Changing(feature)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        if (module.Tier2 is not { Text: true } tier2)
        {
            return;
        }

        group.MapGet("reads", (string? camera, string? from, string? to, string? text, string? list, string? cursor, string[]? @object, HttpContext context,
                CameraStore cameras, TextReadStore reads, IdentityStore people, ListStore lists, EnrichmentCropStore crops) =>
                Reads(context, module, tier2, new ReadsQuery(camera, from, to, text, list, cursor, @object), cameras, reads, people, lists, crops))
            .WithName($"Get{name}Reads").Reading(feature)
            .Produces<ModuleReadsPage>().ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("reads/{id}/crop", (string id, HttpContext context, TextReadStore reads, EnrichmentCropStore crops) =>
                Picture(context, module, tier2, reads, crops, id, wantContext: false))
            .WithName($"Get{name}ReadCrop").Reading(feature)
            .Produces<byte[]>(StatusCodes.Status200OK, "image/jpeg").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapGet("reads/{id}/context", (string id, HttpContext context, TextReadStore reads, EnrichmentCropStore crops) =>
                Picture(context, module, tier2, reads, crops, id, wantContext: true))
            .WithName($"Get{name}ReadContext").Reading(feature)
            .Produces<byte[]>(StatusCodes.Status200OK, "image/jpeg").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    /// <summary>
    /// A read of the module's: any signed-in user, and with the module's feature (its manifest's <c>userAccess</c>; permissions layer 1) at
    /// view or above.
    /// </summary>
    private static RouteHandlerBuilder Reading(this RouteHandlerBuilder route, UserFeature? feature) =>
        feature is null ? route.RequireAccess(AccessAction.UseApp) : route.RequireAccess(AccessAction.UseApp).RequireFeature(feature, FeatureLevel.View);

    /// <summary>
    /// A change to the module's lists or identities: with the module's feature at manage (permissions layer 1); an admin's alone for a module
    /// that declares no feature.
    /// </summary>
    private static RouteHandlerBuilder Changing(this RouteHandlerBuilder route, UserFeature? feature) =>
        feature is null ? route.RequireAccess(AccessAction.ChangeSystemSettings) : route.RequireAccess(AccessAction.UseApp).RequireFeature(feature, FeatureLevel.Manage);

    private static RouteHandlerBuilder Writes(this RouteHandlerBuilder route) => route
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    /// <summary>
    /// Whether the user may read the module's lists and identities, every member's text among them: an admin, a user with the module's
    /// feature at manage (who changes them, so sees them), or a user who may see the recordings of every camera. A camera-scoped user at
    /// view sees none (the read routes refuse only below view, so this narrows what they answer): only the reads of their own cameras, with
    /// the names of the lists those reads matched.
    /// </summary>
    private static bool Readable(HttpContext context, UserFeature? feature) =>
        context.Principal() is { } principal
        && (AccessControl.Decide(principal, AccessAction.ChangeSystemSettings).Allowed
            || (feature is not null && AccessControl.DecideFeature(principal, feature, FeatureLevel.Manage).Allowed)
            || context.RequestServices.GetRequiredService<CameraStore>().List().All(camera => AccessControl.Decide(principal, AccessAction.ViewRecordings, camera.Id).Allowed));

    private static string User(HttpContext context) => context.SignedInUser()?.Name ?? "-";

    private static IReadOnlyList<string> Texts(IdentityStore people, string identityId) => [.. people.Members(identityId).Select(member => member.Value)];

    /// <summary>An identity as an audit row names it: its name, or its first text redacted.</summary>
    /// <summary>A typed text in an audit row's words, never with <see cref="AuditTargets.Placeholder"/> (<see cref="AuditTargets.Plain"/>).</summary>
    private static string Typed(string? text) => AuditTargets.Plain(text);

    private static string Shown(IdentityStore people, string identityId) =>
        people.Get(identityId)?.Name is { Length: > 0 } named ? $"\"{Typed(named)}\""
        : people.Members(identityId) is { Count: > 0 } members ? EnrichmentText.Redact(members[0].Value)
        : "an identity";

    private static ModuleListModel ListModel(ListStore lists, IdentityList list) => new(list.Id, list.Name, lists.Members(list.Id).Count, list.RuleId);

    private static ModuleIdentityModel IdentityModel(IdentityStore people, ListStore lists, Identity identity)
    {
        IReadOnlyList<string> texts = Texts(people, identity.Id);
        return new ModuleIdentityModel(identity.Id, identity.Name ?? (texts.Count > 0 ? texts[0] : string.Empty), texts,
            [.. lists.ListsOf(identity.Id).Select(list => new ModuleNamedRef(list.Id, list.Name))]);
    }

    private static FieldError? NameProblem(string? name, string path = "name") =>
        name is null || name.Trim().Length == 0 || name.Trim().Length > MaxNameLength || name.Any(char.IsControl)
            ? new FieldError(path, string.Create(CultureInfo.InvariantCulture, $"Give it a name of 1 to {MaxNameLength} characters."))
            : null;

    /// <summary>A text as an identity keeps it: normalized, a <c>?</c> kept for a character no camera reads (Q4); null when it is not one.</summary>
    private static string? Entry(string? text)
    {
        if (text is null || text.Contains(EnrichmentText.Any, StringComparison.Ordinal))
        {
            return null;
        }

        int kept = text.Count(c => char.IsLetterOrDigit(c) || c == EnrichmentText.One);
        string entry = EnrichmentText.NormalizePattern(text);
        return entry.Length == 0 || kept > EnrichmentText.MaxLength || entry.All(c => c == EnrichmentText.One) ? null : entry;
    }

    private static string TextMessage => string.Create(CultureInfo.InvariantCulture,
        $"Each text needs letters or digits, at most {EnrichmentText.MaxLength}; a ? stands for one character that cannot be read.");

    private static async Task<IResult> CreateList(HttpContext context, ModuleManifest module, ListStore lists)
    {
        JsonBody.Read<SaveModuleListRequest> body = await JsonBody.ReadAsync<SaveModuleListRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (NameProblem(body.Value!.Name) is { } problem)
        {
            return Problems.Invalid(problem);
        }

        string name = body.Value.Name!.Trim();
        // The list's filter is made with it (Q1); its maker's subscription too, unless an API token made it.
        string? creator = context.SignedInUser()?.Id;
        if (lists.Create(module.Id, name, born: (connection, transaction, made) =>
                ListFilters.Make(connection, transaction, made, creator, creator is null ? [] : [creator])) is not { } list)
        {
            return Problems.Invalid(new FieldError("name", "A list of that name is there already."));
        }

        context.Record(AuditActions.ListChanged, $"{Typed(User(context))} made the list {Typed(name)} of {Typed(module.Name)}.");
        return Results.Created((string?)null, ListModel(lists, list));
    }

    private static async Task<IResult> RenameList(HttpContext context, ModuleManifest module, ListStore lists, string id)
    {
        JsonBody.Read<SaveModuleListRequest> body = await JsonBody.ReadAsync<SaveModuleListRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (lists.Get(id) is not { } list || list.Module != module.Id)
        {
            return Problems.Missing("The list");
        }

        if (NameProblem(body.Value!.Name) is { } problem)
        {
            return Problems.Invalid(problem);
        }

        string name = body.Value.Name!.Trim();
        // Its filter's name follows it while it still bears the old one (1f Task 14), in the same transaction.
        DateTimeOffset now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        if (!lists.Update(id, name, list.Cooldown, list.RuleId, (connection, transaction, before) =>
                ListFilters.Rename(connection, transaction, before.RuleId, before.Name, name, now)))
        {
            return lists.Get(id) is null ? Problems.Missing("The list") : Problems.Invalid(new FieldError("name", "A list of that name is there already."));
        }

        if (name != list.Name)
        {
            context.Record(AuditActions.ListChanged, $"{Typed(User(context))} renamed the list {Typed(list.Name)} of {Typed(module.Name)} to {Typed(name)}.");
        }

        return Results.Ok(ListModel(lists, lists.Get(id)!));
    }

    private static IResult DeleteList(HttpContext context, ModuleManifest module, ListStore lists, string id)
    {
        if (lists.Get(id) is not { } list || list.Module != module.Id)
        {
            return Problems.Missing("The list");
        }

        int members = lists.Members(id).Count;
        // The filter born with it (Q1) goes in the same transaction, with its subscriptions: it matched this list only.
        if (!lists.Delete(id, (connection, transaction, before) => ListFilters.Delete(connection, transaction, before.RuleId)))
        {
            return Problems.Missing("The list");
        }

        context.Record(AuditActions.ListChanged,
            string.Create(CultureInfo.InvariantCulture, $"{Typed(User(context))} deleted the list {Typed(list.Name)} of {Typed(module.Name)}, with its {members} entries; the identities stay."));
        return Results.NoContent();
    }

    private static async Task<IResult> AddMember(HttpContext context, ModuleManifest module, ListStore lists, IdentityStore people, TextReadStore reads, string id)
    {
        JsonBody.Read<AddModuleListMemberRequest> body = await JsonBody.ReadAsync<AddModuleListMemberRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (lists.Get(id) is not { } list || list.Module != module.Id)
        {
            return Problems.Missing("The list");
        }

        ModuleIdentities identities = module.Identities!;
        AddModuleListMemberRequest request = body.Value!;
        string entry;
        string? name = null;
        if (request.ReadId is { } readId)
        {
            if (module.Tier2 is not { Text: true } tier2 || reads.Find(module.Id, tier2.Kind, readId) is not { } read)
            {
                return Problems.Invalid(new FieldError("readId", "The read was not found."));
            }

            entry = EnrichmentText.Normalize(read.Text);
        }
        else
        {
            if (Entry(request.Text) is not { } typed)
            {
                return Problems.Invalid(new FieldError("text", TextMessage));
            }

            if (request.IdentityName is { } given && given.Trim().Length > 0 && NameProblem(given, "vehicleName") is { } problem)
            {
                return Problems.Invalid(problem);
            }

            entry = typed;
            name = request.IdentityName?.Trim() is { Length: > 0 } trimmed ? trimmed : null;
        }

        // The identity whose text folds to the same, the oldest of them, or a new one (D13).
        string key = EnrichmentText.FoldPattern(entry);
        string user = User(context);
        Identity? identity = people.FindByKey(module.Id, key).FirstOrDefault(found => found.Kind == identities.Kind);
        if (identity is null)
        {
            identity = people.Create(module.Id, identities.Kind, name, user);
            people.AddMember(module.Id, identity.Id, identities.Member, entry, key);
        }

        if (!lists.AddMember(module.Id, id, identity.Id, user))
        {
            return Problems.Missing("The list");
        }

        context.Record(AuditActions.ListChanged, $"{Typed(user)} put {Shown(people, identity.Id)} on the list {Typed(list.Name)} of {Typed(module.Name)}.");
        Identity now = people.Get(identity.Id) ?? identity;
        return Results.Created((string?)null, new ModuleListMemberModel(now.Id, now.Name, Texts(people, now.Id)));
    }

    /// <summary>Makes an identity (<paramref name="id"/> null) or replaces one's name and texts.</summary>
    private static async Task<IResult> SaveIdentity(HttpContext context, ModuleManifest module, IdentityStore people, ListStore lists, string? id)
    {
        JsonBody.Read<SaveModuleIdentityRequest> body = await JsonBody.ReadAsync<SaveModuleIdentityRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        ModuleIdentities identities = module.Identities!;
        Identity? held = id is null ? null : people.Get(id);
        if (id is not null && (held is null || held.Module != module.Id || held.Kind != identities.Kind))
        {
            return Problems.Missing("The identity");
        }

        SaveModuleIdentityRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (NameProblem(request.Name) is { } nameProblem)
        {
            errors.Add(nameProblem);
        }

        string?[] entries = [.. (request.Texts ?? []).Select(Entry)];
        if (request.Texts is null || request.Texts.Count == 0 || entries.Any(entry => entry is null))
        {
            errors.Add(new FieldError("texts", TextMessage));
        }
        else
        {
            // A text another identity of the module is known by would make a read belong to two (D13): refused.
            string[] taken = [.. entries.OfType<string>().Where(entry => people.FindByKey(module.Id, EnrichmentText.FoldPattern(entry)).Any(other => other.Id != id))];
            if (taken.Length > 0)
            {
                errors.Add(new FieldError("texts", "A text is another identity's already: add that one to the list instead."));
            }
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        string name = request.Name!.Trim();
        string[] wanted = [.. entries.OfType<string>().Distinct(StringComparer.Ordinal)];
        string user = User(context);
        Identity identity = held ?? people.Create(module.Id, identities.Kind, name, user);
        if (held is not null && held.Name != name)
        {
            people.Rename(held.Id, name);
        }

        IReadOnlyList<IdentityMember> members = people.Members(identity.Id);
        foreach (IdentityMember gone in members.Where(member => !wanted.Contains(member.Value, StringComparer.Ordinal)))
        {
            people.RemoveMember(gone.Id);
        }

        foreach (string entry in wanted.Where(entry => !members.Any(member => member.Value == entry)))
        {
            people.AddMember(module.Id, identity.Id, identities.Member, entry, EnrichmentText.FoldPattern(entry));
        }

        context.Record(AuditActions.IdentityChanged, held is null
            ? string.Create(CultureInfo.InvariantCulture, $"{Typed(user)} made \"{Typed(name)}\" of {Typed(module.Name)}, known by {wanted.Length} texts.")
            : held.Name == name
                ? string.Create(CultureInfo.InvariantCulture, $"{Typed(user)} changed the texts of \"{Typed(name)}\" of {Typed(module.Name)}: {wanted.Length} now.")
                : string.Create(CultureInfo.InvariantCulture, $"{Typed(user)} named {(held.Name is { Length: > 0 } old ? $"\"{Typed(old)}\"" : "an identity")} of {Typed(module.Name)} \"{Typed(name)}\", known by {wanted.Length} texts."));
        Identity saved = people.Get(identity.Id)!;
        ModuleIdentityModel model = IdentityModel(people, lists, saved);
        return held is null ? Results.Created((string?)null, model) : Results.Ok(model);
    }

    private sealed record ReadsQuery(string? Camera, string? From, string? To, string? Text, string? List, string? Cursor, string[]? Objects = null);

    /// <summary>One identity's texts, as a read is matched against them.</summary>
    private sealed record Known(Identity Identity, IReadOnlyList<string> Texts, IReadOnlyList<ModuleNamedRef> Lists);

    private static IResult Reads(HttpContext context, ModuleManifest module, ModuleTier2 tier2, ReadsQuery query, CameraStore cameras, TextReadStore reads,
        IdentityStore people, ListStore lists, EnrichmentCropStore crops)
    {
        if (context.Principal() is not { } principal)
        {
            return Problems.NoSession();
        }

        var errors = new List<FieldError>();
        DateTimeOffset? from = Moment(query.From, "from", errors);
        DateTimeOffset? to = Moment(query.To, "to", errors);
        TextReadCursor? after = null;
        if (query.Cursor is { } cursor)
        {
            // A ranked search's cursor leads with its tier: "<tier>:<at>.<id>".
            int colon = cursor.IndexOf(':', StringComparison.Ordinal);
            int tier = 0;
            bool tiered = colon < 0 || (colon == 1 && int.TryParse(cursor.AsSpan(0, 1), NumberStyles.None, CultureInfo.InvariantCulture, out tier));
            string rest = colon < 0 ? cursor : cursor[(colon + 1)..];
            int dot = rest.IndexOf('.', StringComparison.Ordinal);
            if (tiered && dot > 0 && long.TryParse(rest.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out long atMs) && dot < rest.Length - 1)
            {
                after = new TextReadCursor(atMs, rest[(dot + 1)..], tier);
            }
            else
            {
                errors.Add(new FieldError("cursor", "Give the next page's cursor as it was given."));
            }
        }

        string? text = query.Text is { } typed && typed.Trim().Length > 0 ? typed : null;
        if (text is not null && EnrichmentText.FoldPattern(text).Trim(EnrichmentText.Any).Length == 0)
        {
            errors.Add(new FieldError("text", "Give some letters or digits; ? is one character and * any run."));
        }

        string[]? objects = query.Objects is { Length: > 0 } asked ? [.. asked.Where(id => id.Length > 0).Distinct(StringComparer.Ordinal)] : null;
        if (objects is { Length: > MaxObjects })
        {
            errors.Add(new FieldError("object", string.Create(CultureInfo.InvariantCulture, $"At most {MaxObjects} objects.")));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        // The cameras whose recordings the user may see, narrowed to the one asked for.
        string[] seen = [.. cameras.List().Select(camera => camera.Id)
            .Where(camera => query.Camera is null || camera == query.Camera)
            .Where(camera => AccessControl.Decide(principal, AccessAction.ViewRecordings, camera).Allowed)];

        Known[] known = [.. people.MembersOf(module.Id).GroupBy(member => member.IdentityId, StringComparer.Ordinal)
            .Select(group => people.Get(group.Key) is { } identity
                ? new Known(identity, [.. group.Select(member => member.Value)], [.. lists.ListsOf(identity.Id).Select(list => new ModuleNamedRef(list.Id, list.Name))])
                : null)
            .OfType<Known>()];

        // The SQL narrows by the folded key (keys and GLOB patterns, a length window); the pure matcher decides each row.
        List<string>? patterns = null;
        (int, int)? length = null;
        if (query.List is { } listId)
        {
            patterns = [.. known.Where(each => each.Lists.Any(list => list.Id == listId)).SelectMany(each => each.Texts).Select(Like)];
        }

        // From three characters without a wildcard a text is a ranked search: the reads the trigram index finds as the
        // text, starting with it, holding it, or one edit off it, in that order, newest first within each.
        // While the index is still being filled (TextIndexFill), the search key alone: the whole text and one character off it.
        IReadOnlyList<TextReadFound>? found = text is not null && EnrichmentText.PartQuery(text) is not null
            ? reads.Search(text, new TextReadScope([tier2.Kind], module.Id, seen, from, to))
            : null;
        if (text is not null && patterns is null && found is null)
        {
            // The query's own matches: its pattern, or without a wildcard every key one edit away (D9), so the SQL finds them all at once.
            patterns = [.. EnrichmentText.SearchPatterns(text)];
        }

        var items = new List<ModuleReadModel>();
        string? next = null;
        (int lastTier, long lastAt, string lastId) = (0, 0, string.Empty);
        TextReadCursor? scan = after;
        int batch = PageSize * 4;
        while (items.Count <= PageSize)
        {
            IReadOnlyList<TextRead> rows = reads.Page(module.Id, tier2.Kind, seen, from, to, scan, patterns, length, batch, objects, tier2.ConsensusKey, found);
            foreach (TextRead row in rows)
            {
                scan = new TextReadCursor(row.At.ToUnixTimeMilliseconds(), row.Id, row.Tier);
                if (text is not null && EnrichmentText.SearchMatchOf(text, row.Text, parts: true) is null)
                {
                    continue;
                }

                Known[] matched = [.. known.Where(each => each.Texts.Any(entry => EnrichmentText.Matches(entry, row.Text)))];
                ModuleNamedRef[] onLists = [.. matched.SelectMany(each => each.Lists).DistinctBy(list => list.Id).OrderBy(list => list.Name, StringComparer.Ordinal)];
                if (query.List is { } wanted && !onLists.Any(list => list.Id == wanted))
                {
                    continue;
                }

                if (items.Count == PageSize)
                {
                    next = found is null
                        ? string.Create(CultureInfo.InvariantCulture, $"{lastAt}.{lastId}")
                        : string.Create(CultureInfo.InvariantCulture, $"{lastTier}:{lastAt}.{lastId}");
                    break;
                }

                items.Add(ReadModel(module, row, onLists, matched.FirstOrDefault(), crops) with { Match = MatchOf(text, row.Text), Part = PartOf(text, row.Text) });
                (lastTier, lastAt, lastId) = (row.Tier, row.At.ToUnixTimeMilliseconds(), row.Id);
            }

            if (next is not null || rows.Count < batch)
            {
                break;
            }
        }

        return Results.Ok(new ModuleReadsPage(items, next));
    }

    /// <summary>The address of a read's crop, relative to the app (<c>api/v1/&lt;module&gt;/reads/{id}/crop</c>): the reads' and a list match's push.</summary>
    public static string CropPath(ModuleManifest module, string readId) => ReadPath(module, readId) + "/crop";

    private static string ReadPath(ModuleManifest module, string readId)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(readId);
        return module.ApiPrefix.TrimStart('/') + "/reads/" + Uri.EscapeDataString(readId);
    }

    private static ModuleReadModel ReadModel(ModuleManifest module, TextRead row, IReadOnlyList<ModuleNamedRef> lists, Known? identity, EnrichmentCropStore crops)
    {
        string url = ReadPath(module, row.Id);
        bool cropKept = EnrichmentCropStore.IsCrop(row.CropRef) && crops.PathOf(row.CropRef!) is not null;
        bool contextKept = EnrichmentCropStore.IsCrop(row.CropRef) && crops.PathOf(EnrichmentCropStore.ContextOf(row.CropRef!)) is not null;
        ModuleNamedRef? vehicle = identity is null ? null : new ModuleNamedRef(identity.Identity.Id, identity.Identity.Name ?? (identity.Texts.Count > 0 ? identity.Texts[0] : string.Empty));
        return new ModuleReadModel(row.Id, row.ObjectId, row.CameraId, row.At, row.Text, row.Confidence, lists, vehicle, CropPath(module, row.Id), url + "/context",
            cropKept, contextKept, row.Low, null, row.Format, row.Country, row.Script);
    }

    /// <summary>How a read matched the text asked for: <c>exact</c>, <c>similar</c>, <c>near</c> or <c>part</c>; null without a text.</summary>
    private static string? MatchOf(string? text, string read) =>
        text is null ? null
        : EnrichmentText.MatchesAsWritten(text, read) ? "exact"
        : EnrichmentText.SearchMatchOf(text, read, parts: true) switch
        {
            TextSearchMatch.Exact => "similar",
            TextSearchMatch.Prefix or TextSearchMatch.Part => "part",
            _ => "near",
        };

    /// <summary>
    /// Where the text asked for sits in a read found as a part of it or one edit off a part of it; null for a whole-text match or without
    /// a text.
    /// </summary>
    private static ModuleTextPart? PartOf(string? text, string read) =>
        text is not null && EnrichmentText.PartQuery(text) is not null && EnrichmentText.Find(text, read, parts: true) is { } hit
            && hit.Match != TextSearchMatch.Exact && hit.Length < EnrichmentText.Normalize(read).Length
            && EnrichmentText.InText(read, hit) is { Length: > 0 } at
            ? new ModuleTextPart(at.Start, at.Length)
            : null;

    /// <summary>A folded entry or pattern as a <c>GLOB</c> pattern over the search key: <c>?</c> one character, <c>*</c> any run.</summary>
    private static string Like(string entry) => EnrichmentText.FoldPattern(entry);

    private static DateTimeOffset? Moment(string? value, string path, List<FieldError> errors)
    {
        if (value is null)
        {
            return null;
        }

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at))
        {
            return at;
        }

        errors.Add(new FieldError(path, "Give a time as ISO 8601."));
        return null;
    }

    private static async Task<IResult> Picture(HttpContext context, ModuleManifest module, ModuleTier2 tier2, TextReadStore reads, EnrichmentCropStore crops, string id, bool wantContext)
    {
        if (context.Principal() is not { } principal)
        {
            return Problems.NoSession();
        }

        if (reads.Find(module.Id, tier2.Kind, id) is not { } read)
        {
            return Problems.Missing("The read");
        }

        if (Access.CameraRefusal(context, principal, AccessAction.ViewRecordings, null, read.CameraId, "The read") is { } refused)
        {
            return refused;
        }

        // A crop taken by the cap, or a context picture only the job's best read kept, is gone: the read says so (cropKept, contextKept).
        if (!EnrichmentCropStore.IsCrop(read.CropRef) || crops.PathOf(wantContext ? EnrichmentCropStore.ContextOf(read.CropRef!) : read.CropRef!) is not { } path)
        {
            return Problems.Missing("The picture");
        }

        context.Response.Headers.CacheControl = "private, no-cache";
        if (context.RequestServices.GetService<PrivacyMasks>() is not { } masks || masks.Revision(read.CameraId).Length == 0)
        {
            return Results.File(path, "image/jpeg");
        }

        // A camera with privacy masks: the masks are laid over the part of the frame the picture was cut from, on the box.
        // A picture whose place is not known (cut by an older AI host) is not shown at all. The read's text is a detection's, made on the
        // whole picture, and stays.
        EnrichmentWindows windows = context.RequestServices.GetRequiredService<EnrichmentStore>().WindowsOf(read.Id);
        if ((wantContext ? windows.Context : windows.Crop) is not { } window)
        {
            return Problems.Missing("The picture");
        }

        return await context.RequestServices.GetRequiredService<MaskedPictures>().GetAsync(read.CameraId, path, window, context.RequestAborted).ConfigureAwait(false) switch
        {
            MaskedPicture.AsKept kept => Results.File(kept.Path, "image/jpeg"),
            MaskedPicture.Masked made => Results.File(made.Jpeg, "image/jpeg"),
            MaskedPicture.Busy => FootageSearchApi.Busy(context),
            _ => Problems.Missing("The picture"),
        };
    }
}
