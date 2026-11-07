using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// A delivery step a module's code adds, registered as a service. It runs only when its module's manifest
/// declares it (<see cref="ModuleManifest.DeliverySteps"/>, at the slot named there, under <see cref="ModuleDeliveryStep.DeliveryPermission"/>)
/// and only while that module is on and licensed. The core never names a module: it reads the manifests.
/// </summary>
public interface IModuleDeliveryPolicy : IDeliveryPolicy
{
    /// <summary>The id of the module whose manifest declares this step.</summary>
    string ModuleId { get; }
}

/// <summary>
/// The delivery pipeline the dispatcher asks for each notice: the built-in steps (the level's channels in Settings, the
/// subscription's visible override, quiet hours and pause), each module's declared steps at their slots while the module is on, then the
/// critical guarantee. A module step its manifest does not declare is refused at start and logged, never run.
/// </summary>
public sealed class DeliveryPipeline
{
    private readonly List<(int Order, IModuleDeliveryPolicy Step, ModuleManifest Module)> _modules = [];
    private readonly SettingsStore? _settings;

    public DeliveryPipeline(IEnumerable<IModuleDeliveryPolicy> steps, ModuleRegistry? registry, SettingsStore? settings, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(logger);
        _settings = settings;
        var refused = new List<string>();
        foreach (IModuleDeliveryPolicy step in steps)
        {
            if (registry?.Find(step.ModuleId) is { } module
                && module.DeliverySteps.FirstOrDefault(declared => declared.Id == step.Id) is { } declared)
            {
                _modules.Add((declared.Order, step, module));
            }
            else
            {
                refused.Add($"{step.ModuleId}.{step.Id}");
                ControlLog.DeliveryStepRefused(logger, step.ModuleId, step.Id);
            }
        }

        Refused = refused;
    }

    /// <summary>The module steps refused at start, as <c>module.step</c>: their manifests do not declare them.</summary>
    public IReadOnlyList<string> Refused { get; }

    /// <summary>The pipeline of only the built-in steps: a host or a test with no modules.</summary>
    public static DeliveryPipeline BuiltInOnly(ILogger logger) => new([], null, null, logger);

    /// <summary>Where this notice goes, and what is done with it.</summary>
    public DeliveryPlan Plan(DeliveryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        IEnumerable<(int, IDeliveryPolicy)> steps = DeliveryPolicies.BuiltIn;
        if (_modules.Count > 0)
        {
            StoredSettingsView? view = _settings is null ? null : new StoredSettingsView(_settings.Snapshot());
            string[] cameras = request.Event.CameraId is { } camera ? [camera] : [];
            steps = steps.Concat(_modules
                .Where(one => ModuleLicence.IsGranted(one.Module.Id) && (view is null || ModuleState.IsOn(one.Module, view, cameras)))
                .Select(one => (one.Order, (IDeliveryPolicy)one.Step)));
        }

        return DeliveryPolicies.Run(steps, request);
    }
}
