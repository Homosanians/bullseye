namespace Bullseye.Control.Host.Modules.Added;

/// <summary>Where a module stands, as its program is told.</summary>
/// <param name="Status">
/// In one word: waiting (for the manifest), broken (the last manifest has mistakes), asking (an administrator has to allow it), asking_more (it works and asks for more),
/// connected, not_connected (no channel is open), over_limit, needs_key, off or developer_mode_off.
/// </param>
/// <param name="Reason">Why it may do nothing now: not_allowed_yet, module_off or developer_mode_off. Null while it may.</param>
/// <param name="Rights">The rights it was given.</param>
/// <param name="AskedRights">The rights it asks for that no one has answered yet.</param>
/// <param name="RefusedRights">The rights it asks for that were answered with "Not now". It works without them.</param>
/// <param name="Cameras">The cameras it was given, whatever its rights. None before it is allowed.</param>
/// <param name="OpenEvents">Its events that have not ended.</param>
/// <param name="Problems">What is wrong with the last manifest it sent. What it was before goes on.</param>
public sealed record ModuleState(
    string Status,
    string? Reason,
    IReadOnlyList<string> Rights,
    IReadOnlyList<string> AskedRights,
    IReadOnlyList<string> RefusedRights,
    IReadOnlyList<ModuleCamera> Cameras,
    ModuleLimitsModel Limits,
    IReadOnlyList<OpenModuleEvent> OpenEvents,
    IReadOnlyList<ModuleProblem> Problems);

/// <summary>A mistake in the manifest.</summary>
/// <param name="Path">The field it is in, such as events[0].kind; $ for the whole text.</param>
/// <param name="Message">What is wrong, for who writes the module.</param>
public sealed record ModuleProblem(string Path, string Message);

/// <summary>A camera the module was given.</summary>
public sealed record ModuleCamera(string Id, string Name);

/// <summary>How much the module may ask for.</summary>
/// <param name="RequestsPerMinute">How many requests it may make in a minute, at all addresses together.</param>
public sealed record ModuleLimitsModel(int RequestsPerMinute);

/// <summary>An event of the module that has not ended.</summary>
/// <param name="SenderId">The id the module gave it.</param>
public sealed record OpenModuleEvent(string SenderId, string Camera, string Kind, double StartedSecondsAgo);

/// <summary>
/// The manifest for the OpenAPI document alone: what is sent is read by <see cref="PackageManifestReader"/>, which answers every mistake at once.
/// Its form is <c>src/Bullseye.Contracts/module-package.schema.json</c>.
/// </summary>
/// <param name="Schema">The version of this form: 1.</param>
/// <param name="Id">The module's id. It stays the same: another id is another module.</param>
/// <param name="Version">Its version, major.minor.patch.</param>
/// <param name="Name">Its name by language. English (en) is needed.</param>
/// <param name="Author">Who made it.</param>
/// <param name="Rights">What it asks for: read, images, names, see_mode, switch_mode, send_events.</param>
/// <param name="Events">The kinds of events it sends.</param>
public sealed record ModuleManifestModel(
    int Schema,
    string Id,
    string Version,
    IReadOnlyDictionary<string, string> Name,
    string Author,
    IReadOnlyList<string> Rights,
    IReadOnlyList<ModuleEventKindModel> Events);

/// <summary>A kind of event the module sends.</summary>
/// <param name="Name">What people call it, by language. English (en) is needed.</param>
/// <param name="Icon">The picture beside the event, by its name. Left out: the picture of an unknown kind.</param>
public sealed record ModuleEventKindModel(string Kind, IReadOnlyDictionary<string, string> Name, string? Icon = null);
