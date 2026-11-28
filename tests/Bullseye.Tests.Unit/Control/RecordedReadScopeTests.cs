using System.Reflection;
using System.Text.Json;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Tier2;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The guard on the media core's read scope (<c>CameraSettings.tier2_reads</c>): every kind of tier-2 job reads a camera's recordings, so whatever
/// can queue one for a camera must open that camera's recordings, and a push must follow the switch. A new job class, a new tier-2 module or a
/// new switch a kind hangs on fails here until it is wired, rather than having its reads refused on the owner's box.
/// </summary>
public class RecordedReadScopeTests
{
    /// <summary>The constants of <see cref="Tier2Classes"/> that name no job class.</summary>
    private static readonly HashSet<string> NotClasses = [Tier2Classes.RecheckUsage];

    private static IReadOnlyList<ModuleManifest> Modules { get; } = ModuleRegistry.Builtin().All;

    /// <summary>Every switch a kind hangs on, off.</summary>
    private static readonly SettingsLayer NothingReads = new()
    {
        Plates = false,
        SmartSearch = false,
        FaceRecognition = false,
        DetectionEnabled = false,
        DetectionRecheckSkipped = false,
    };

    private static EffectiveSettings With(params string[] on)
    {
        var problems = new List<SettingProblem>();
        SettingsLayer layer = SettingsCodec.Apply(
            NothingReads, on.ToDictionary(path => path, _ => JsonDocument.Parse("true").RootElement, StringComparer.Ordinal), problems);
        Assert.Empty(problems);
        return SettingsResolver.Resolve(BuiltInDefaults.Settings, layer).Settings;
    }

    private static IEnumerable<string> JobClasses() =>
        typeof(Tier2Classes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field is { IsLiteral: true } && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Where(klass => !NotClasses.Contains(klass));

    [Fact]
    public void Every_job_class_is_either_a_modules_own_or_a_core_kind_that_says_when_it_reads()
    {
        Assert.All(JobClasses(), klass =>
        {
            bool module = RecordedReadScope.ModuleClasses.Contains(klass);
            bool core = RecordedReadScope.CoreKinds.Any(kind => kind.Klass == klass);
            Assert.True(module ^ core, $"The job class {klass} reads recordings: list it in RecordedReadScope as a module's class or as a core kind with its switch.");
        });
        Assert.Equal(Tier2Classes.InOrder.Order(StringComparer.Ordinal), JobClasses().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_tier2_module_opens_the_recordings_of_a_camera_it_is_switched_on_for()
    {
        ModuleManifest[] tier2 = [.. Modules.Where(module => module.Tier2 is not null)];
        Assert.Contains(tier2, module => module.Id == "plates");
        Assert.Contains(tier2, module => module.Id == "smart_search");
        Assert.Contains(tier2, module => module.Id == "faces");
        Assert.All(tier2, module =>
        {
            Assert.False(RecordedReadScope.JobsRead(With(), Modules), "Nothing on opens nothing.");

            Assert.True(RecordedReadScope.JobsRead(With(module.Switch.Setting), Modules));

            // A module marked coming later queues nothing, so its switch stored on opens nothing (least privilege) until it ships.
            Assert.False(RecordedReadScope.JobsRead(With(module.Switch.Setting), [module with { ComingLater = true }]));
        });
    }

    [Fact]
    public void A_module_that_ships_opens_reads_from_the_day_it_ships_with_no_code_here()
    {
        ModuleManifest faces = Assert.Single(Modules, module => module.Id == "faces");
        ModuleManifest later = faces with { ComingLater = true };

        Assert.False(RecordedReadScope.JobsRead(With(faces.Switch.Setting), [.. Modules.Where(module => module.Id != "faces"), later]));
        Assert.True(RecordedReadScope.JobsRead(With(faces.Switch.Setting), [.. Modules.Where(module => module.Id != "faces"), later with { ComingLater = false }]));
    }

    [Fact]
    public void Every_core_kind_opens_the_recordings_of_a_camera_it_is_on_for_and_not_of_one_it_is_off_for()
    {
        Assert.Contains(RecordedReadScope.CoreKinds, kind => kind.Klass == Tier2Classes.Recheck);
        Assert.All(RecordedReadScope.CoreKinds.Where(kind => kind.Settings.Count > 0), kind =>
        {
            Assert.False(kind.On(With(), Modules));
            EffectiveSettings on = With([.. kind.Settings]);
            Assert.True(kind.On(on, Modules), $"{kind.Klass} with its settings on is on.");
            Assert.True(RecordedReadScope.JobsRead(on, Modules), $"{kind.Klass} on must open the camera's recordings.");
        });
    }

    [Fact]
    public void The_second_look_is_on_where_the_dispatcher_and_the_sweep_say_it_is()
    {
        CoreReadKind recheck = Assert.Single(RecordedReadScope.CoreKinds, kind => kind.Klass == Tier2Classes.Recheck);
        Assert.True(recheck.On(With(SettingPaths.DetectionEnabled, SettingPaths.DetectionRecheckSkipped), Modules));
        Assert.False(recheck.On(With(SettingPaths.DetectionRecheckSkipped), Modules));
        Assert.False(recheck.On(With(SettingPaths.DetectionEnabled), Modules));
    }

    [Fact]
    public void With_nothing_on_no_queued_job_reads_the_cameras_recordings()
    {
        Assert.False(RecordedReadScope.JobsRead(With(), Modules));
        Assert.False(RecordedReadScope.JobsRead(With(SettingPaths.DetectionEnabled), Modules));
    }

    [Fact]
    public void An_analysis_replay_is_a_reader_of_its_own_that_opens_no_camera_to_the_jobs()
    {
        // An administrator replays any camera with footage under a replay grant the media core takes for that camera and span alone: the allow-list,
        // which every other grant also needs, stays the queued jobs' own (least privilege).
        Assert.Contains(RecordedReadScope.Replay, RecordedReadScope.Readers);
        Assert.False(RecordedReadScope.Grants(With(), Modules));
        Assert.False(RecordedReadScope.Grants(With(SettingPaths.DetectionEnabled), Modules));
    }

    /// <summary>What each way the control host signs a read grant is for: every reader of recordings goes through one of them.</summary>
    private static readonly Dictionary<string, string[]> GrantIssuers = new(StringComparer.Ordinal)
    {
        [nameof(ReadGrants.ForJob)] = [.. Tier2Classes.InOrder],
        [nameof(ReadGrants.ForRange)] = [Tier2Classes.Reindex],
        [nameof(ReadGrants.ForAll)] = [Tier2Classes.Reindex],
        [nameof(ReadGrants.ForReplay)] = [RecordedReadScope.Replay],
    };

    [Fact]
    public void Every_kind_of_read_grant_is_for_a_reader_the_scope_lists()
    {
        // No read reaches the media core without a grant: a new way to sign one is a new reader, and fails here until the scope lists it.
        string[] issuers = [.. typeof(ReadGrants).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => method.Name.StartsWith("For", StringComparison.Ordinal) && method.ReturnType == typeof(string))
            .Select(method => method.Name).Distinct()];
        Assert.Equal(GrantIssuers.Keys.Order(StringComparer.Ordinal), issuers.Order(StringComparer.Ordinal));
        Assert.All(GrantIssuers.Values.SelectMany(readers => readers), reader => Assert.Contains(reader, RecordedReadScope.Readers));
        Assert.All(RecordedReadScope.Readers, reader => Assert.Contains(GrantIssuers.Values, readers => readers.Contains(reader)));
    }

    [Fact]
    public void Every_setting_the_scope_reads_pushes_a_configuration_when_it_changes()
    {
        IReadOnlyList<string> read = RecordedReadScope.Settings(Modules);
        Assert.Contains(SettingPaths.SmartSearch, read);
        Assert.Contains(SettingPaths.DetectionRecheckSkipped, read);
        Assert.All(read, path => Assert.Contains(RecorderBoundSettings.All, binding => binding.Path == path && binding.ContractField == "CameraSettings.tier2_reads"));
        Assert.All(Modules.Where(module => module.Tier2 is not null), module => Assert.Contains(module.Switch.Setting, read));
        Assert.All(RecordedReadScope.CoreKinds, kind => Assert.All(kind.Settings, path => Assert.Contains(path, read)));
    }
}
