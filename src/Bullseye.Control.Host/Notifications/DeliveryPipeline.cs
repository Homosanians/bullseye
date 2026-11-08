using System.Collections.Concurrent;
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
/// subscription's visible override, quiet hours and pause), each module's declared steps at their slots while the module is on (an additive
/// point: by slot, then module id), then the critical guarantee. A module step its manifest does not declare is refused at start and logged,
/// never run.
/// <para>
/// A module never brings Bullseye down (2026-11-08): a step that throws is passed over (the plan stays as before it), logged with
/// its module, and the critical guarantee still holds; after <see cref="BreakAfter"/> failures in a row the step's breaker opens and it is
/// skipped until the host starts again, its module shown as failed (<see cref="FailedModules"/>, <c>GET modules</c>).
/// </para>
/// </summary>
public sealed class DeliveryPipeline
{
    /// <summary>Failures in a row after which a module's step is cut off (its circuit breaker opens).</summary>
    public const int BreakAfter = 3;

    private readonly List<(int Order, IModuleDeliveryPolicy Step, ModuleManifest Module)> _modules = [];
    private readonly ConcurrentDictionary<IModuleDeliveryPolicy, int> _failures = new();
    private readonly ConcurrentDictionary<string, bool> _failedModules = new(StringComparer.Ordinal);
    private readonly SettingsStore? _settings;
    private readonly ILogger _logger;

    public DeliveryPipeline(IEnumerable<IModuleDeliveryPolicy> steps, ModuleRegistry? registry, SettingsStore? settings, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(logger);
        _settings = settings;
        _logger = logger;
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

        _modules.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Module.Id, b.Module.Id));
        Refused = refused;
    }

    /// <summary>The module steps refused at start, as <c>module.step</c>: their manifests do not declare them.</summary>
    public IReadOnlyList<string> Refused { get; }

    /// <summary>The modules with a delivery step cut off by its breaker: shown as failed.</summary>
    public IReadOnlySet<string> FailedModules => _failedModules.Keys.ToHashSet(StringComparer.Ordinal);

    /// <summary>The pipeline of only the built-in steps: a host or a test with no modules.</summary>
    public static DeliveryPipeline BuiltInOnly(ILogger logger) => new([], null, null, logger);

    /// <summary>Where this notice goes, and what is done with it. Never throws for a step's failure.</summary>
    public DeliveryPlan Plan(DeliveryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        IEnumerable<(int Order, IDeliveryPolicy Step)> steps = DeliveryPolicies.BuiltIn;
        if (_modules.Count > 0)
        {
            StoredSettingsView? view = _settings is null ? null : new StoredSettingsView(_settings.Snapshot());
            string[] cameras = request.Event.CameraId is { } camera ? [camera] : [];
            steps = steps.Concat(_modules
                .Where(one => !Broken(one.Step) && ModuleLicence.IsGranted(one.Module.Id) && (view is null || ModuleState.IsOn(one.Module, view, cameras)))
                .Select(one => (one.Order, (IDeliveryPolicy)new Watched(this, one.Step))));
        }

        // Built-ins hold slots no module may take, so a stable order by slot keeps modules by module id within one.
        return DeliveryPolicies.Run(steps.OrderBy(step => step.Order), request, Failed);
    }

    private bool Broken(IModuleDeliveryPolicy step) => _failures.TryGetValue(step, out int count) && count >= BreakAfter;

    private void Failed(IDeliveryPolicy step, Exception error)
    {
        if (step is not Watched watched)
        {
            ControlLog.DeliveryStepFailed(_logger, "core", step.Id, error.GetType().Name);
            return;
        }

        IModuleDeliveryPolicy failing = watched.Inner;
        ControlLog.DeliveryStepFailed(_logger, failing.ModuleId, failing.Id, error.GetType().Name);
        if (_failures.AddOrUpdate(failing, 1, (_, count) => count + 1) >= BreakAfter && _failedModules.TryAdd(failing.ModuleId, true))
        {
            ControlLog.DeliveryStepCutOff(_logger, failing.ModuleId, failing.Id, BreakAfter);
        }
    }

    private void Succeeded(IModuleDeliveryPolicy step) => _failures.TryUpdate(step, 0, _failures.GetValueOrDefault(step));

    /// <summary>A module's step, its successes counted back to zero failures in a row.</summary>
    private sealed class Watched(DeliveryPipeline pipeline, IModuleDeliveryPolicy inner) : IDeliveryPolicy
    {
        public IModuleDeliveryPolicy Inner => inner;

        public string Id => inner.Id;

        public DeliveryPlan Apply(DeliveryRequest request, DeliveryPlan plan)
        {
            DeliveryPlan next = inner.Apply(request, plan);
            pipeline.Succeeded(inner);
            return next;
        }
    }
}
