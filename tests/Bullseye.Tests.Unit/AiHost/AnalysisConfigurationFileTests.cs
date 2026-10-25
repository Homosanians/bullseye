using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.AiHost;

public sealed class AnalysisConfigurationFileTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    private static AnalysisConfiguration Configuration(long version) => new()
    {
        Version = version,
        Model = "yolox-s",
        SiteId = "0123456789abcdef0123456789abcdef",
        Cameras =
        {
            new CameraAnalysis
            {
                CameraId = "gate",
                Detector = true,
                RateFps = 5,
                MinScore = 0.5,
                Labels = { "person" },
                Zones = { new Zone { Id = "z1", Kind = "alert", Points = { new Point { X = 0.1f, Y = 0.2f }, new Point { X = 0.9f, Y = 0.2f }, new Point { X = 0.5f, Y = 0.9f } } } },
            },
        },
    };

    [Fact]
    public void A_saved_configuration_is_loaded_whole()
    {
        AnalysisConfigurationFile.Save(_directory.Path, Configuration(4));

        AnalysisConfiguration? loaded = AnalysisConfigurationFile.Load(_directory.Path);

        Assert.Equal(Configuration(4), loaded);
        Assert.True(File.Exists(Path.Combine(_directory.Path, "ai", "analysis.json")));
    }

    [Fact]
    public void With_no_file_there_is_nothing_to_load()
    {
        Assert.Null(AnalysisConfigurationFile.Load(_directory.Path));
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_not_used()
    {
        Directory.CreateDirectory(Path.Combine(_directory.Path, "ai"));
        File.WriteAllText(Path.Combine(_directory.Path, "ai", "analysis.json"), "{ not json");

        Assert.Null(AnalysisConfigurationFile.Load(_directory.Path));
    }

    [Fact]
    public void A_torn_write_leaves_the_previous_file()
    {
        AnalysisConfigurationFile.Save(_directory.Path, Configuration(1));

        // The process dies after the new file is written and before it is moved into place.
        Assert.Throws<InvalidOperationException>(() =>
            AnalysisConfigurationFile.Save(_directory.Path, Configuration(2), _ => throw new InvalidOperationException("killed")));

        Assert.Equal(1, AnalysisConfigurationFile.Load(_directory.Path)!.Version);
    }

    [Fact]
    public void A_half_written_file_left_beside_the_real_one_is_ignored_and_removed_by_the_next_save()
    {
        AnalysisConfigurationFile.Save(_directory.Path, Configuration(1));
        string leftover = Path.Combine(_directory.Path, "ai", "analysis.json.deadbeef.tmp");
        File.WriteAllText(leftover, "{\"version\": \"9");

        Assert.Equal(1, AnalysisConfigurationFile.Load(_directory.Path)!.Version);
        AnalysisConfigurationFile.Save(_directory.Path, Configuration(2));

        Assert.Equal(2, AnalysisConfigurationFile.Load(_directory.Path)!.Version);
        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public void A_field_a_newer_release_wrote_is_ignored()
    {
        Directory.CreateDirectory(Path.Combine(_directory.Path, "ai"));
        File.WriteAllText(Path.Combine(_directory.Path, "ai", "analysis.json"), "{\"version\":\"3\",\"fromTheFuture\":true}");

        Assert.Equal(3, AnalysisConfigurationFile.Load(_directory.Path)!.Version);
    }
}
