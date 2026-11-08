using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Bullseye.Control.Host.Modules;

/// <summary>A module's declared resources: estimates until the module's <c>measured</c> is true (D6b).</summary>
public sealed record ModuleBudgetModel(double MemoryMiB, double CpuShare, double GpuSecondsPerHour);

/// <summary>A screen a module adds, and where its menu entry goes: <c>main</c>, <c>settings</c> or <c>none</c>.</summary>
public sealed record ModuleScreenModel(string Id, string Route, string Menu);

/// <summary>
/// One module as the web app sees it. <paramref name="On"/> is on globally or for any camera (D2), and
/// <paramref name="OnCameras"/> names the cameras it is on for whose recordings the user may see (a module's data is read with
/// ViewRecordings, as plate reads are). <paramref name="State"/> is <c>on</c> or
/// <c>off</c> (later also <c>failed</c>, <c>needs_models</c> and <c>no_worker</c>). <paramref name="Worker"/> is the worker it is
/// placed on and <paramref name="Backlog"/> its queued tier-2 jobs: null until worker placement and the tier-2 queue exist.
/// The switch is set through the settings API, at the path its <paramref name="Switch"/> names; there is no second way.
/// </summary>
public sealed record ModuleModel(
    string Id,
    string Version,
    string Name,
    bool On,
    IReadOnlyList<string> OnCameras,
    bool Licensed,
    string State,
    string? Worker,
    ModuleBudgetModel Budget,
    bool Measured,
    int? Backlog,
    string Switch,
    IReadOnlyList<string> Settings,
    IReadOnlyList<ModuleScreenModel> Screens,
    IReadOnlyList<string> SearchFilters,
    IReadOnlyList<string> EventKinds,
    string ApiPrefix);

/// <summary><c>GET /api/v1/modules</c>: every module and whether it is on, for every signed-in user, since the UI of a module exists only while it is on.</summary>
public static class ModulesApi
{
    public const string StateOn = "on";
    public const string StateOff = "off";
    public const string StateFailed = "failed";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("modules", (HttpContext context, ModuleRegistry registry, SettingsStore settings, CameraStore cameras, Notifications.DeliveryPipeline delivery) =>
        {
            Principal viewer = context.Principal()!;
            string[] all = [.. cameras.List().Select(camera => camera.Id)];
            var view = new StoredSettingsView(settings.Snapshot());
            return Results.Ok(Build(registry, view, all, id => AccessControl.Decide(viewer, AccessAction.ViewRecordings, id).Allowed, delivery.FailedModules));
        })
        .WithName("GetModules").WithTags("Modules")
        .RequireAccess(AccessAction.UseApp)
        .Produces<IReadOnlyList<ModuleModel>>();
    }

    /// <param name="failed">The modules cut off by a breaker (a delivery step that kept failing): their state is <c>failed</c>.</param>
    internal static IReadOnlyList<ModuleModel> Build(
        ModuleRegistry registry, ISettingsView settings, IReadOnlyList<string> cameras, Func<string, bool> sees, IReadOnlySet<string>? failed = null) =>
    [
        .. registry.All.Select(module =>
        {
            bool licensed = ModuleLicence.IsGranted(module.Id);
            bool on = ModuleState.IsOn(module, settings, cameras);
            return new ModuleModel(
                module.Id,
                module.Version,
                module.Name,
                on,
                [.. ModuleState.OnCameras(module, settings, cameras).Where(sees)],
                licensed,
                failed?.Contains(module.Id) == true ? StateFailed : on && licensed ? StateOn : StateOff,
                null,
                new ModuleBudgetModel(module.Budget.MemoryMiB, module.Budget.CpuShare, module.Budget.GpuSecondsPerHour),
                module.Budget.Measured,
                null,
                module.Switch.Setting,
                module.Settings,
                [.. module.Screens.Select(screen => new ModuleScreenModel(screen.Id, screen.Route, screen.Menu))],
                module.SearchFilters,
                module.EventKinds,
                module.ApiPrefix);
        }),
    ];
}
