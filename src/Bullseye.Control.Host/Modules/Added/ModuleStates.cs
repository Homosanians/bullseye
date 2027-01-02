using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>What a module is told of itself. It holds nothing of other modules, of people, or of a camera that it was not given.</summary>
internal sealed class ModuleStates(AddedModules modules, CameraStore cameras, ModulePresence presence, Func<ProgramLimits> limits)
{
    /// <summary>Where the module stands now; null when it is removed or being removed.</summary>
    public ModuleState? Of(string source)
    {
        if (modules.Look(source) is not { Module: { Stage: ModuleStage.Live } module } look)
        {
            return null;
        }

        TokenRights rights = module.Allowed ? module.Rights : TokenRights.None;
        IReadOnlyList<string> waiting = ModuleRightRules.NamesOf((module.Asked?.Rights ?? TokenRights.None) & ~rights);
        bool isRefused = module.Allowed && module.RefusedRevision == module.Revision;
        return new ModuleState(
            ModuleStatuses.NameOf(ModuleStatuses.Of(module, look.DeveloperMode, look.Mistakes.Count > 0, presence.IsConnected(module.Number))),
            ModuleRefusals.StandingOf(look.DeveloperMode, module.Allowed, module.On),
            ModuleRightRules.NamesOf(rights),
            isRefused ? [] : waiting,
            isRefused ? waiting : [],
            module.Allowed ? [.. cameras.List().Where(camera => module.Cameras?.Contains(camera.Id) != false).Select(camera => new ModuleCamera(camera.Id, camera.Name))] : [],
            new ModuleLimitsModel(limits().RequestsPerMinute),

            // No address takes an event of a module yet.
            [],
            [.. look.Mistakes.Select(mistake => new ModuleProblem(mistake.Path, mistake.Message))]);
    }
}
