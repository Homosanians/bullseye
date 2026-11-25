using System.Diagnostics.Metrics;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Media.Host;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Who may read which camera's recordings, on the real path: the control host's pushed configuration as the media core maps it, and the media core's
/// serve-mode policy over the grants the control host signs. The allow-list opens a camera to the queued jobs on for it; a re-index grant reads only the
/// cameras its module is on for; an analysis replay reads under its own grant, for one camera and one span, whatever is switched on.
/// </summary>
public sealed class ReplayReadScopeTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset From = Now.AddMinutes(-10);
    private static readonly GrantRequester Admin = new("u1", "Ann", "192.0.2.5");

    private readonly TempDirectory _directory = new();
    private readonly Meter _meter = new("Bullseye.Tests.ReplayReadScope." + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _time = new(Now);
    private readonly string _keys;
    private readonly ReadGrants _grants;

    public ReplayReadScopeTests()
    {
        _keys = Path.Combine(_directory.Path, "keys");
        Directory.CreateDirectory(_keys);
        _grants = new ReadGrants(_keys, _time, new NoAudit(), _meter);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _directory.Dispose();
    }

    private static readonly SettingsLayer NothingReads = new()
    {
        Plates = false,
        SmartSearch = false,
        FaceRecognition = false,
        DetectionEnabled = false,
        DetectionRecheckSkipped = false,
    };

    /// <summary>The media core's policy over the configuration the control host pushes for gate and yard, with these camera layers.</summary>
    private GrantedReadPolicy Policy(Dictionary<string, SettingsLayer> layers)
    {
        CameraRecord Camera(string id) => new(id, id, "CameraSim", "H264 Dual", "192.0.2.10", null, "main", "sub", Now.AddDays(-1));
        Wire.DesiredConfiguration desired = DesiredConfigurationBuilder.Build(
            1, [Camera("gate"), Camera("yard")], id => new CameraSecret("viewer", "sim-password", new Uri($"rtsp://192.0.2.10/{id}/main"), new Uri($"rtsp://192.0.2.10/{id}/sub")),
            NothingReads, layers);
        CoreConfiguration core = WireMapping.ToCore(desired, 0, out _, out _);
        return new GrantedReadPolicy(new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(_keys), _time), new Tier2CameraPolicy(() => core));
    }

    private static Wire.RecordedRead Read(string camera, DateTimeOffset from, DateTimeOffset to) =>
        new() { CameraId = camera, Role = Wire.StreamRole.Sub, FromUnixMs = from.ToUnixTimeMilliseconds(), ToUnixMs = to.ToUnixTimeMilliseconds() };

    [Fact]
    public void A_replay_of_a_camera_with_plates_smart_search_and_the_second_look_off_is_allowed_its_read_under_its_own_grant()
    {
        GrantedReadPolicy policy = Policy([]);
        string grant = _grants.ForReplay("gate", From, From.AddSeconds(30), TimeSpan.FromMinutes(2), Admin);

        Assert.True(new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(_keys), _time).TryRead(grant, out ReadGrant? read));
        Assert.Equal((ReadGrant.Replay, "gate"), (read.Kind, read.CameraId));
        Assert.True(policy.Allows(Read("gate", From, From.AddSeconds(30)), grant));
    }

    [Fact]
    public void A_replay_grant_reads_its_own_camera_and_span_alone()
    {
        GrantedReadPolicy policy = Policy([]);
        string grant = _grants.ForReplay("gate", From, From.AddSeconds(30), TimeSpan.FromMinutes(2), Admin);

        Assert.False(policy.Allows(Read("yard", From, From.AddSeconds(30)), grant));
        Assert.False(policy.Allows(Read("gate", From, From.AddMinutes(5)), grant));
        Assert.False(policy.Allows(Read("gate", From.AddSeconds(-1), From.AddSeconds(10)), grant));
    }

    [Fact]
    public void Only_a_replay_a_signed_in_user_started_is_signed_a_replay_grant()
    {
        Assert.Throws<ArgumentException>(() => _grants.ForReplay("gate", From, From.AddSeconds(30), TimeSpan.FromMinutes(2), new GrantRequester(null, null, null)));
    }

    [Fact]
    public void A_job_grant_of_a_camera_with_no_job_on_is_refused()
    {
        var job = new Tier2Job
        {
            JobId = "j",
            CameraId = "gate",
            Module = "plates",
            Klass = Tier2Classes.Detection,
            FromUnixMs = From.ToUnixTimeMilliseconds(),
            ToUnixMs = From.AddSeconds(10).ToUnixTimeMilliseconds(),
            ReadStream = Tier2ReadWindows.Sub,
        };
        job.MomentsUnixMs.Add(From.AddSeconds(5).ToUnixTimeMilliseconds());
        string grant = _grants.ForJob(job);
        Wire.RecordedRead read = Read("gate", From.AddSeconds(5), From.AddSeconds(5).AddMilliseconds(1));

        // The same grant reads gate once plates are on there: it is the allow-list that refuses it, not the grant.
        Assert.True(Policy(new() { ["gate"] = new() { Plates = true } }).Allows(read, grant));
        Assert.False(Policy([]).Allows(read, grant));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_re_index_grant_of_a_module_on_for_one_camera_never_reads_another(bool yardHasAnotherModuleOn)
    {
        // Plates are on for gate alone; yard has nothing on, or smart search, which puts it on the allow-list for smart search's own jobs.
        var layers = new Dictionary<string, SettingsLayer> { ["gate"] = new() { Plates = true } };
        if (yardHasAnotherModuleOn)
        {
            layers["yard"] = new() { SmartSearch = true };
        }

        GrantedReadPolicy policy = Policy(layers);
        string grant = _grants.ForAll(["gate"], From.AddHours(-1), Now, Admin)!;

        Assert.True(policy.Allows(Read("gate", From, From.AddSeconds(10)), grant));
        Assert.False(policy.Allows(Read("yard", From, From.AddSeconds(10)), grant));
    }

    private sealed class NoAudit : IAuditLog
    {
        public void Write(AuditEntry entry)
        {
        }
    }
}
