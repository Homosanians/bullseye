using System.Text.Json;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The hourly host log pruning reads the server log days and never stops on a failed run.</summary>
public sealed class HostLogRetentionTests : IDisposable
{
    private readonly LogsHarness _logs = new();
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;

    public HostLogRetentionTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _logs.Time, _logs.Meter);
    }

    private string Folder => Path.Combine(_logs.Directory.Path, "logs");

    public void Dispose()
    {
        _control.Dispose();
        _logs.Dispose();
    }

    [Fact]
    public void A_run_uses_the_default_seven_days()
    {
        string old = Aged("media.2.jsonl", 8);
        string young = Aged("media.1.jsonl", 6);

        int deleted = new HostLogRetention(Folder, _settings, _logs.Time, _logs.Loggers).PruneNow();

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
        Assert.Contains("1 host log files older than the kept days were deleted", _logs.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("media.2", _logs.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_follows_the_saved_days()
    {
        Assert.True(_settings.UpdateGlobal(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "logs.host_days": 10 }""")!).IsSaved);
        string kept = Aged("media.2.jsonl", 8);
        string old = Aged("media.3.jsonl", 11);

        int deleted = new HostLogRetention(Folder, _settings, _logs.Time, _logs.Loggers).PruneNow();

        Assert.Equal(1, deleted);
        Assert.True(File.Exists(kept));
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void A_run_with_no_logs_folder_deletes_nothing()
    {
        Assert.Equal(0, new HostLogRetention(Folder, _settings, _logs.Time, _logs.Loggers).PruneNow());
    }

    [Fact]
    public void A_failed_run_does_not_throw()
    {
        // A path no file system takes makes the pruner itself throw; the run logs it and returns.
        var retention = new HostLogRetention(Folder + "\0bad", _settings, _logs.Time, _logs.Loggers);

        Assert.Equal(0, retention.PruneNow());
        Assert.Contains("could not be pruned (ArgumentException)", _logs.Logs.Text, StringComparison.Ordinal);
    }

    private string Aged(string name, int days)
    {
        string path = Path.Combine(Folder, name);
        Directory.CreateDirectory(Folder);
        File.WriteAllText(path, "{}\n");
        File.SetLastWriteTimeUtc(path, (_logs.Time.GetUtcNow() - TimeSpan.FromDays(days)).UtcDateTime);
        return path;
    }
}
