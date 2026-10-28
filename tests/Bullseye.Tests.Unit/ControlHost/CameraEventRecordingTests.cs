using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A camera's view of which event types are recorded: kept until a settings save, and failing toward recording.</summary>
public sealed class CameraEventRecordingTests : IDisposable
{
    private const string Motion = "events.record.onvif_profile_t.motion";

    private readonly LogsHarness _logs = new();
    private readonly Meter _meter = new("Bullseye.Control.CameraEventRecordingTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;

    public CameraEventRecordingTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _logs.Time, _meter);
        new CameraStore(_control, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), _logs.Time).Add(
            new CameraRecord("gate", "Gate", "Acme", "Dome", "192.0.2.10", null, null, null, _logs.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), null));
    }

    private static SettingsLayer RecordMotion(bool on) =>
        new() { EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { [Motion] = on } };

    private CameraEventRecording Recording() => new(_settings, "gate", _logs.Loggers.CreateLogger("test"));

    [Fact]
    public void A_thousand_events_cost_one_settings_read()
    {
        Assert.True(_settings.SaveGlobal(RecordMotion(false)).IsSaved);
        CameraEventRecording recording = Recording();

        for (int i = 0; i < 1000; i++)
        {
            Assert.False(recording.Records("onvif_profile_t", "motion"));
            Assert.True(recording.Records("onvif_profile_m", "person"));
        }

        Assert.Equal(1, recording.Reads);
    }

    [Fact]
    public void A_save_of_the_global_layer_or_the_cameras_takes_effect_at_the_next_event()
    {
        CameraEventRecording recording = Recording();
        Assert.True(recording.Records("onvif_profile_t", "motion"));

        Assert.True(_settings.SaveGlobal(RecordMotion(false)).IsSaved);
        Assert.False(recording.Records("onvif_profile_t", "motion"));

        Assert.True(_settings.SaveCamera("gate", RecordMotion(true)).IsSaved);
        Assert.True(recording.Records("onvif_profile_t", "motion"));
        Assert.Equal(3, recording.Reads);
    }

    [Fact]
    public void A_save_that_changes_nothing_does_not_make_the_next_event_read_again()
    {
        Assert.True(_settings.SaveGlobal(RecordMotion(false)).IsSaved);
        CameraEventRecording recording = Recording();
        recording.Records("onvif_profile_t", "motion");

        Assert.True(_settings.SaveGlobal(RecordMotion(false)).IsSaved);
        recording.Records("onvif_profile_t", "motion");

        Assert.Equal(1, recording.Reads);
    }

    [Fact]
    public void Settings_that_cannot_be_read_record_the_event_and_warn_once_until_they_can_again()
    {
        Assert.True(_settings.SaveGlobal(RecordMotion(false)).IsSaved);
        CameraEventRecording recording = Recording();
        Run("ALTER TABLE settings RENAME TO settings_away;");

        // Motion is switched off, but nothing says so that can be read: it is recorded, and the warning is given once.
        Assert.True(recording.Records("onvif_profile_t", "motion"));
        Assert.True(recording.Records("onvif_profile_t", "motion"));
        CapturedLogs.Line warning = Assert.Single(Warnings());
        Assert.Contains("Camera=gate", warning.Values);

        // Readable again: the setting applies, and nothing more is logged.
        Run("ALTER TABLE settings_away RENAME TO settings;");
        Assert.False(recording.Records("onvif_profile_t", "motion"));
        Assert.Single(Warnings());
    }

    [Fact]
    public void A_camera_status_report_is_recorded_even_when_a_stored_layer_says_off()
    {
        // A row written before status reports were refused: Motion off, and the processor's load off with it.
        Assert.True(_settings.SaveGlobal(RecordMotion(false)).IsSaved);
        Run($$"""UPDATE settings SET json = '{"{{Motion}}":false,"events.record.onvif_profile_t.vendor.Monitoring/ProcessorUsage":false}' WHERE scope = 'global';""");
        CameraEventRecording recording = Recording();

        Assert.True(recording.Records("onvif_profile_t", "vendor.Monitoring/ProcessorUsage"));
        Assert.False(recording.Records("onvif_profile_t", "motion"));
    }

    [Fact]
    public void An_input_signal_makes_no_event_until_a_layer_switches_it_on()
    {
        CameraEventRecording recording = Recording();
        Assert.False(recording.Records("onvif_profile_t", "io_input"));
        Assert.False(recording.Records("onvif_profile_t", "vendor.VideoSource/ImageTooDark/ImagingService"));
        Assert.True(recording.Records("onvif_profile_t", "motion"));

        Assert.True(_settings.SaveCamera("gate", new SettingsLayer
        {
            EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { ["events.record.onvif_profile_t.io_input"] = true },
        }).IsSaved);
        Assert.True(recording.Records("onvif_profile_t", "io_input"));
    }

    [Fact]
    public void A_type_that_is_not_recorded_is_noted_as_seen_and_a_recorded_one_or_a_status_report_is_not()
    {
        var seen = new SeenKindStore(_logs.Database, _logs.Time);
        CameraEventRecording recording = new(_settings, "gate", _logs.Loggers.CreateLogger("test"), seen);

        Assert.False(recording.Records("onvif_profile_t", "io_input"));
        Assert.True(recording.Records("onvif_profile_t", "motion"));
        Assert.True(recording.Records("onvif_profile_t", "vendor.Monitoring/ProcessorUsage"));

        Assert.Equal([("onvif_profile_t", "io_input", (string?)"gate")], seen.Kinds());
    }

    [Fact]
    public void Without_a_settings_store_every_type_has_its_default()
    {
        CameraEventRecording recording = new(null, "gate", _logs.Loggers.CreateLogger("test"));

        Assert.False(recording.Records("onvif_profile_t", "io_input"));
        Assert.True(recording.Records("onvif_profile_t", "tamper"));
    }

    private List<CapturedLogs.Line> Warnings() =>
        [.. _logs.Logs.Lines.Where(line => line.Level == LogLevel.Warning && line.Message.Contains("cannot be read from the settings", StringComparison.Ordinal))];

    private void Run(string sql)
    {
        using SqliteConnection connection = _control.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        _meter.Dispose();
        _logs.Dispose();
    }
}
