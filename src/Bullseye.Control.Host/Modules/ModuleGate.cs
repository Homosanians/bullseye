using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// The one check of D2 and D3 on a module's API section. While a module is off on every camera (or its licence is not granted),
/// a write under its prefix answers 409 <see cref="Problems.ModuleOff"/>; its reads always answer, since its data is kept until
/// deleted, and so does a route marked <see cref="AnswersWhileModuleOff"/> (its delete-all). It goes by the request's path, so a
/// module's route needs nothing of its own to be gated. It runs after the session gate: a request with no session is 401 first.
/// </summary>
public static class ModuleGate
{
    /// <summary>Gates every request under a module's API prefix.</summary>
    public static IApplicationBuilder UseModuleGate(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (Holds(context) is { } module)
        {
            await Problems.Of(
                StatusCodes.Status409Conflict,
                Problems.ModuleOff,
                $"{module.Name} is off",
                $"Switch {module.Name} on for a camera to change its data. Its data is kept and can still be read or deleted.",
                extensions: new Dictionary<string, object?> { ["module"] = module.Id }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    });

    /// <summary>Marks a module's route that answers while the module is off: its delete-all ("delete everything this module made").</summary>
    public static RouteHandlerBuilder AnswersWhileModuleOff(this RouteHandlerBuilder route) =>
        route.WithMetadata(new AnswersWhileOffMetadata());

    /// <summary>The module that refuses this request, or null when it goes on.</summary>
    private static ModuleManifest? Holds(HttpContext context)
    {
        if (IsRead(context.Request.Method) || context.GetEndpoint()?.Metadata.GetMetadata<AnswersWhileOffMetadata>() is not null)
        {
            return null;
        }

        ModuleRegistry? registry = context.RequestServices.GetService<ModuleRegistry>();
        if (registry?.OwnerOf(context.Request.Path) is not { } module)
        {
            return null;
        }

        if (!ModuleLicence.IsGranted(module.Id))
        {
            return module;
        }

        SettingsStore settings = context.RequestServices.GetRequiredService<SettingsStore>();
        CameraStore cameras = context.RequestServices.GetRequiredService<CameraStore>();
        bool on = ModuleState.IsOn(module, new StoredSettingsView(settings.Snapshot()), cameras.List().Select(camera => camera.Id));
        return on ? null : module;
    }

    private static bool IsRead(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

    private sealed class AnswersWhileOffMetadata;
}

/// <summary>The stored setting layers as <see cref="ISettingsView"/>: one snapshot, so every camera is read from the same save.</summary>
public sealed class StoredSettingsView(StoredSettings stored) : ISettingsView
{
    public EffectiveSettings GlobalSettings() => stored.ResolveGlobal().Settings;

    public EffectiveSettings CameraSettings(string cameraId) => stored.Resolve(cameraId).Settings;
}
