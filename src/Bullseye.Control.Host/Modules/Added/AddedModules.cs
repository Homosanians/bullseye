using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Modules.Added;

public enum AllowOutcome
{
    Done,
    Changed,
    NothingAsked,
}

public sealed record ModuleAnswer(AddedModule Module, string? Refusal, IReadOnlyList<FieldError> Problems);

/// <summary>The modules people added, as they are now.</summary>
public sealed class AddedModules(AddedModuleStore store, IReadOnlySet<string> builtinIds, ILogger? logger = null)
{
#pragma warning disable CS0067
    public event Action<AddedModule>? Changed;
#pragma warning restore CS0067

    public IReadOnlyList<AddedModule> All => store.List();

    public IEnumerable<FilterListGroup> FilterGroups => [];

    public AddedModule? Find(string source) => All.FirstOrDefault(module => module.Source == source);

    public bool IsOn(string source) => logger is null && builtinIds.Contains(source);

    public ModuleAnswer Receive(long number, ReadOnlySpan<byte> manifest) => new(Find(ModuleSource.Of(number))!, null, []);

    public AllowOutcome Allow(long number, int revision, IReadOnlyList<string>? cameras, UserRecord by) => AllowOutcome.NothingAsked;

    public void NotNow(long number, int revision)
    {
    }

    public void SetOn(long number, bool on)
    {
    }

    public void SetCameras(long number, IReadOnlyList<string>? cameras)
    {
    }
}
