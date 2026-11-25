using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Settings;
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
/// An analysis replay's reads on the real path: the control host's pushed configuration, as the media core maps it, and the media core's serve-mode
/// policy over the grant the replay is sent with. An administrator replays a camera with no background work on: its read must not be refused.
/// </summary>
public sealed class ReplayReadScopeTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly Meter _meter = new("Bullseye.Tests.ReplayReadScope." + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        _meter.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void A_replay_of_a_camera_with_plates_smart_search_and_the_second_look_off_is_allowed_its_read()
    {
        var nothing = new SettingsLayer { Plates = false, SmartSearch = false, FaceRecognition = false, DetectionEnabled = false, DetectionRecheckSkipped = false };
        var camera = new CameraRecord("gate", "gate", "CameraSim", "H264 Dual", "192.0.2.10", null, "main", "sub", Now.AddDays(-1));
        Wire.DesiredConfiguration desired = DesiredConfigurationBuilder.Build(
            1, [camera], _ => new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")), nothing,
            new Dictionary<string, SettingsLayer>());
        CoreConfiguration core = WireMapping.ToCore(desired, 0, out _, out _);

        var time = new ManualTimeProvider(Now);
        string keys = Path.Combine(_directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var grants = new ReadGrants(keys, time, new NoAudit(), _meter);
        var policy = new GrantedReadPolicy(new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(keys), time), new Tier2CameraPolicy(() => core));
        DateTimeOffset from = Now.AddMinutes(-10);
        string grant = grants.ForReplay("gate", from, from.AddSeconds(30), TimeSpan.FromMinutes(2));
        var read = new Wire.RecordedRead { CameraId = "gate", Role = Wire.StreamRole.Sub, FromUnixMs = from.ToUnixTimeMilliseconds(), ToUnixMs = from.AddSeconds(30).ToUnixTimeMilliseconds() };

        Assert.True(policy.Allows(read, grant));

        // The grant still bounds it: another camera, or a window past the one signed, is refused.
        Wire.RecordedRead yard = read.Clone();
        yard.CameraId = "yard";
        Wire.RecordedRead longer = read.Clone();
        longer.ToUnixMs = from.AddMinutes(5).ToUnixTimeMilliseconds();
        Assert.False(policy.Allows(yard, grant));
        Assert.False(policy.Allows(longer, grant));
    }

    private sealed class NoAudit : IAuditLog
    {
        public void Write(AuditEntry entry)
        {
        }
    }
}
