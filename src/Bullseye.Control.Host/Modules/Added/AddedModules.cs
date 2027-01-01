using System.Collections.Frozen;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>What came of a person's "Allow".</summary>
public enum AllowOutcome
{
    Done,

    /// <summary>The module asks for something else than what the person was shown. Nothing was granted.</summary>
    Changed,

    /// <summary>It asks for nothing, or no more. Nothing was granted.</summary>
    NothingAsked,
}

/// <summary>What a module is answered when it sends its manifest.</summary>
/// <param name="Module">The module after it.</param>
/// <param name="Refusal">Why the manifest is not this module's; null when it is.</param>
/// <param name="Problems">The mistakes in the manifest. With any, or with a refusal, nothing was changed.</param>
public sealed record ModuleAnswer(AddedModule Module, string? Refusal, IReadOnlyList<FieldError> Problems);

public sealed record ModuleLook(AddedModule Module, bool DeveloperMode, IReadOnlyList<FieldError> Mistakes);

/// <summary>
/// The modules people added, as they are now. The built-in ones are fixed at the start (<see cref="ModuleRegistry"/>); these come, change and go
/// while the server runs, so the list is taken from the store after each change and whoever reads it has one whole list. What is changed here is
/// decided on the module as it is in the write, never on this list.
/// <para>
/// It does not follow a key: that one was used, was last used at some moment or has ended after a day without use is told by no one. Who needs
/// that asks the store (<see cref="AddedModuleStore.FindByKey"/>, <see cref="AddedModuleStore.List"/>).
/// </para>
/// </summary>
public sealed class AddedModules
{
    /// <summary>The groups stand after the built-in modules' and before other people's, one place each: there are at most <see cref="AddedModuleStore.Most"/>.</summary>
    private const int FirstGroupOrder = 250;

    private readonly AddedModuleStore _store;
    private readonly IReadOnlySet<string> _builtinIds;
    private readonly ILogger? _logger;
    private readonly Lock _reading = new();
    private volatile Snapshot _now;

    /// <summary>True when the list could not be read after a change: whoever asks for it next tries again.</summary>
    private volatile bool _isStale;

    /// <param name="builtinIds">The ids of Bullseye's own modules, which no added one may take.</param>
    public AddedModules(AddedModuleStore store, IReadOnlySet<string> builtinIds, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(builtinIds);
        _store = store;
        _builtinIds = builtinIds;
        _logger = logger;

        // Once, at the start: a row is damaged, or written by another version, while the server is down.
        foreach (AddedModule module in store.List().Where(module => module.Stage == ModuleStage.Live && ManifestChange.AskAgain(module) != module))
        {
            store.Change(module.Number, ManifestChange.AskAgain);
        }

        _now = Read();
        store.Changed += Refresh;
    }

    /// <summary>
    /// Raised with the number of each module that a change was of, once the list has it, and of every one when developer mode is switched. It says
    /// that something changed and not what: of two changes at once the older may be told last, so a listener reads the list (<see cref="Find"/>,
    /// <see cref="IsOn"/>), which is never older than what it is told of. That a module asked something of Bullseye, or sent an event, is no
    /// change of it.
    /// </summary>
    public event Action<long>? Changed;

    /// <summary>Every module, the first added first, those being removed and what remains of removed ones too.</summary>
    public IReadOnlyList<AddedModule> All => Now().All;

    /// <summary>The group of each module that has a name, on or off (<see cref="ModuleFilters"/> says which are shown).</summary>
    public IEnumerable<FilterListGroup> FilterGroups =>
        All.Where(module => module is { Stage: ModuleStage.Live, Manifest: not null })
            .Select((module, place) => new FilterListGroup(module.Source, module.NameIn(null), FirstGroupOrder + place));

    public AddedModule? Find(string source) => Now().BySource.GetValueOrDefault(source);

    public ModuleLook? Look(string source) => Find(source) is { } module ? new ModuleLook(module, _now.DeveloperMode, []) : null;

    /// <summary>Whether the module does anything now: a person allowed it and has not switched it off, and developer mode is on.</summary>
    public bool IsOn(string source)
    {
        Snapshot now = Now();
        return now.DeveloperMode && now.BySource.GetValueOrDefault(source) is { Stage: ModuleStage.Live, Allowed: true, On: true, Manifest: not null };
    }

    /// <summary>Takes the manifest a module sends. What of it waits for a person is <see cref="ManifestChange.Apply"/>'s to say.</summary>
    /// <exception cref="KeyNotFoundException">There is no such module, or it is being removed.</exception>
    public ModuleAnswer Receive(long number, ReadOnlySpan<byte> manifest)
    {
        AddedModule module = Find(ModuleSource.Of(number)) ?? throw NoSuchModule();
        RequireLive(module);

        // A module keeps its id when a later Bullseye has one of its own by that id, or it could never say anything new again.
        string? own = (module.Manifest ?? module.Asked)?.Id;
        (PackageManifest? sent, IReadOnlyList<FieldError> problems) =
            PackageManifestReader.Read(manifest, own is null ? _builtinIds : _builtinIds.Where(id => id != own).ToHashSet(StringComparer.Ordinal));
        if (sent is null)
        {
            return new ModuleAnswer(module, null, problems);
        }

        string? refusal = null;
        AddedModule after = Change(number, held =>
        {
            (AddedModule changed, refusal) = ManifestChange.Apply(held, sent);
            return changed;
        });
        return new ModuleAnswer(after, refusal, []);
    }

    /// <summary>
    /// Allows what the module asks for, if that is still the request <paramref name="revision"/>, the one the person was shown.
    /// </summary>
    /// <param name="cameras">
    /// The cameras it reaches, null for all of them, later ones too. Only for a module that was not allowed before: another one keeps its own
    /// (<see cref="SetCameras"/>).
    /// </param>
    /// <exception cref="KeyNotFoundException">There is no such module, or it is being removed.</exception>
    /// <exception cref="NotAnAdministratorException"><paramref name="by"/> is no active administrator any more.</exception>
    public AllowOutcome Allow(long number, int revision, IReadOnlyList<string>? cameras, UserRecord by)
    {
        var outcome = AllowOutcome.Done;
        _ = _store.Allow(number, by, (held, others) =>
        {
            RequireLive(held);
            outcome = held.Asked is null ? AllowOutcome.NothingAsked : held.Revision != revision ? AllowOutcome.Changed : AllowOutcome.Done;
            return outcome == AllowOutcome.Done ? ManifestChange.Allow(held, others, cameras) : held;
        }) ?? throw NoSuchModule();
        return outcome;
    }

    /// <summary>
    /// Hides the request <paramref name="revision"/> of a module that works without what it asks for. One that was never allowed goes on asking,
    /// as nothing else would show that it waits; and a request that has changed since is not what the person answered.
    /// </summary>
    /// <exception cref="KeyNotFoundException">There is no such module, or it is being removed.</exception>
    public void NotNow(long number, int revision) =>
        Change(number, held => held is { Allowed: true, Asked: not null } && held.Revision == revision ? held with { RefusedRevision = revision } : held);

    /// <exception cref="KeyNotFoundException">There is no such module, or it is being removed.</exception>
    public void SetOn(long number, bool on) => Change(number, held => held with { On = on });

    /// <param name="cameras">The cameras it reaches from now on, null for all of them, later ones too.</param>
    /// <exception cref="KeyNotFoundException">There is no such module, or it is being removed.</exception>
    public void SetCameras(long number, IReadOnlyList<string>? cameras) => Change(number, held => held with { Cameras = cameras });

    private static KeyNotFoundException NoSuchModule() => new("There is no such module.");

    private static void RequireLive(AddedModule module)
    {
        if (module.Stage != ModuleStage.Live)
        {
            throw NoSuchModule();
        }
    }

    private AddedModule Change(long number, Func<AddedModule, AddedModule> change) => _store.Change(number, held =>
    {
        RequireLive(held);
        return change(held);
    }) ?? throw NoSuchModule();

    private Snapshot Now()
    {
        if (_isStale)
        {
            try
            {
                Refresh();
            }
            catch (SqliteException)
            {
                // The list of before is the best there is. What a module may do is asked of the store at each request, and not of this.
            }
        }

        return _now;
    }

    private Snapshot Read()
    {
        IReadOnlyList<AddedModule> all = _store.List();
        return new Snapshot(_store.DeveloperMode, all, all.ToFrozenDictionary(module => module.Source, StringComparer.Ordinal));
    }

    private void Refresh()
    {
        Snapshot before, now;

        // Read and put in place as one: of two changes at once, the list that was read first must not come last.
        lock (_reading)
        {
            before = _now;
            try
            {
                _now = now = Read();
                _isStale = false;
            }
            catch
            {
                _isStale = true;
                throw;
            }
        }

        foreach (AddedModule module in now.All)
        {
            if (before.DeveloperMode != now.DeveloperMode || before.BySource.GetValueOrDefault(module.Source) is not { } was || !IsSame(was, module))
            {
                AddedModuleStore.Tell(Changed, listener => listener(module.Number), _logger);
            }
        }
    }

    /// <summary>Whether nothing a person or the module's program changed is different. When it was last there and what it sent is neither.</summary>
    private static bool IsSame(AddedModule was, AddedModule now) =>
        CameraLists.AreSame(was.Cameras, now.Cameras)
        && was.OldKinds.SequenceEqual(now.OldKinds)
        && now with
        {
            Cameras = was.Cameras,
            OldKinds = was.OldKinds,
            LastSeen = was.LastSeen,
            CountedDay = was.CountedDay,
            CountedEvents = was.CountedEvents,
            Key = now.Key with { FirstUsed = was.Key.FirstUsed },
        }
        == was;

    private sealed record Snapshot(bool DeveloperMode, IReadOnlyList<AddedModule> All, FrozenDictionary<string, AddedModule> BySource);
}
