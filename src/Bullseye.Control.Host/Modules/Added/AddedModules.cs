using System.Collections.Concurrent;
using System.Collections.Frozen;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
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
/// <param name="Wait">How long the module is to wait before it may change its manifest again; null when this one was taken, or changed nothing.</param>
public sealed record ModuleAnswer(AddedModule Module, string? Refusal, IReadOnlyList<FieldError> Problems, TimeSpan? Wait = null);

/// <summary>An added module with what stands beside its record.</summary>
/// <param name="DeveloperMode">Whether any added module may do anything.</param>
/// <param name="Mistakes">What is wrong with the last manifest its program sent; empty when it was taken, or when none came since the server started.</param>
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
    private readonly ManifestAllowance _allowance;
    private readonly Lock _reading = new();

    /// <summary>
    /// The mistakes of the modules whose last manifest had some. Kept nowhere else: a program sends its manifest at each start, and they are back
    /// then.
    /// </summary>
    private readonly ConcurrentDictionary<long, IReadOnlyList<FieldError>> _mistakes = new();
    private volatile Snapshot _now;

    /// <summary>True when the list could not be read after a change: whoever asks for it next tries again.</summary>
    private volatile bool _isStale;

    /// <param name="builtinIds">The ids of Bullseye's own modules, which no added one may take.</param>
    public AddedModules(AddedModuleStore store, IReadOnlySet<string> builtinIds, TimeProvider time, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(builtinIds);
        ArgumentNullException.ThrowIfNull(time);
        _store = store;
        _builtinIds = builtinIds;
        _allowance = new ManifestAllowance(time);
        _logger = logger;

        // Once, at the start: a row is damaged, or written by another version, while the server is down.
        foreach (AddedModule module in store.List().Where(module => module.Stage == ModuleStage.Live && ManifestChange.AskAgain(module) != module))
        {
            try
            {
                store.Change(module.Number, ManifestChange.AskAgain);
            }
            catch (SqliteException error)
            {
                // The disk is full, say. The server does not stay down for one module: that one may do nothing, as if it were written.
                store.HoldBack(module.Number);
                if (logger is not null)
                {
                    ControlLog.ModuleAskAgainNotWritten(logger, module.Number, error.GetType().Name);
                }
            }
        }

        _now = Read();
        store.Changed += Refresh;
    }

    /// <summary>
    /// Raised with the number of each module that a change was of, once the list has it, or whose manifest has other mistakes than before, and of every one when developer mode is switched. It says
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

    /// <summary>The module with all that says where it stands.</summary>
    public ModuleLook? Look(string source)
    {
        Snapshot now = Now();
        return now.BySource.GetValueOrDefault(source) is { } module ? new ModuleLook(module, now.DeveloperMode, _mistakes.GetValueOrDefault(module.Number) ?? []) : null;
    }

    /// <summary>Whether the module does anything now: a person allowed it and has not switched it off, and developer mode is on.</summary>
    public bool IsOn(string source)
    {
        Snapshot now = Now();
        return now.DeveloperMode && now.BySource.GetValueOrDefault(source) is { Stage: ModuleStage.Live, Allowed: true, On: true, Manifest: not null };
    }

    /// <summary>
    /// Takes the manifest a module sends. What of it waits for a person is <see cref="ManifestChange.Apply"/>'s to say. One that changes something
    /// is taken only as often as <see cref="ManifestAllowance"/> lets it; the same again costs nothing.
    /// </summary>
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
            Remember(number, problems, isCounted: false);
            return new ModuleAnswer(module, null, problems);
        }

        string? refusal = null;
        TimeSpan? wait = null;
        bool isCounted = false;
        AddedModule after = Change(
            number,
            held =>
            {
                (AddedModule changed, refusal) = ManifestChange.Apply(held, sent);
                return changed;
            },
            mayWrite: () => isCounted = (wait = _allowance.Take(number)) is null);
        if (wait is not null)
        {
            return new ModuleAnswer(after, null, [], wait);
        }

        Remember(number, refusal is null ? [] : [MistakeOf(refusal)], isCounted);
        return new ModuleAnswer(after, refusal, []);
    }

    /// <summary>The refusal of another module's manifest as a mistake in the one field it is about.</summary>
    internal static FieldError MistakeOf(string refusal) => new("id", refusal);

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
            held = ManifestChange.AskAgain(held);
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

    /// <summary>
    /// Keeps the mistakes of a module's last manifest, and tells of it only when they are others than before. A module that has changed too much
    /// wakes no one by it: whoever asks where it stands is told of them all the same.
    /// </summary>
    /// <param name="isCounted">Whether this manifest was counted as a change already.</param>
    private void Remember(long number, IReadOnlyList<FieldError> mistakes, bool isCounted)
    {
        lock (_mistakes)
        {
            if ((_mistakes.GetValueOrDefault(number) ?? []).SequenceEqual(mistakes))
            {
                return;
            }

            if (mistakes.Count > 0)
            {
                _mistakes[number] = mistakes;
            }
            else
            {
                _mistakes.TryRemove(number, out _);
            }
        }

        if (isCounted || _allowance.Take(number) is null)
        {
            AddedModuleStore.Tell(Changed, listener => listener(number), _logger);
        }
    }

    private static KeyNotFoundException NoSuchModule() => new("There is no such module.");

    private static void RequireLive(AddedModule module)
    {
        if (module.Stage != ModuleStage.Live)
        {
            throw NoSuchModule();
        }
    }

    private AddedModule Change(long number, Func<AddedModule, AddedModule> change, Func<bool>? mayWrite = null) => _store.Change(
        number,
        held =>
        {
            RequireLive(held);
            return change(ManifestChange.AskAgain(held));
        },
        mayWrite: mayWrite) ?? throw NoSuchModule();

    private Snapshot Now()
    {
        if (_isStale)
        {
            try
            {
                Refresh(onlyIfStale: true);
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
        // As it is to be written and could not be at the start: what is changed of it next writes that too.
        IReadOnlyList<AddedModule> all = [.. _store.List().Select(module => module.Stage == ModuleStage.Live ? ManifestChange.AskAgain(module) : module)];
        return new Snapshot(_store.DeveloperMode, all, all.ToFrozenDictionary(module => module.Source, StringComparer.Ordinal));
    }

    private void Refresh() => Refresh(onlyIfStale: false);

    /// <param name="onlyIfStale">True for a reader of the list: another one may have read it anew while this one waited, and once is enough.</param>
    private void Refresh(bool onlyIfStale)
    {
        Snapshot before, now;

        // Read and put in place as one: of two changes at once, the list that was read first must not come last.
        lock (_reading)
        {
            if (onlyIfStale && !_isStale)
            {
                return;
            }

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

        foreach (long gone in _mistakes.Keys.Except(now.All.Where(module => module.Stage == ModuleStage.Live).Select(module => module.Number)))
        {
            _mistakes.TryRemove(gone, out _);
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
