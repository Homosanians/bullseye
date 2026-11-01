using Bullseye.Control.Domain.SystemHealth;
using Bullseye.Control.Host.SystemHealth;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost.SystemHealth;

public sealed class HistoryFileTests : IDisposable
{
    private const long Minute = 60_000;
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);

    private string FilePath => Path.Combine(_directory.Path, "system-metrics.bin");

    public void Dispose() => _directory.Dispose();

    private HistoryFile Open() => new(FilePath, _time, NullLogger<HistoryFile>.Instance);

    private static Dictionary<string, double?> Values(params (string Key, double? Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value);

    private static long MinutesAgo(int minutes) => Now.ToUnixTimeMilliseconds() - (minutes * Minute);

    [Fact]
    public void Appended_minutes_load_back()
    {
        HistoryFile file = Open();
        file.Append(MinutesAgo(2), Values((SeriesKey.CpuRecording, 12.5), (SeriesKey.Load, null)));
        file.Append(MinutesAgo(1), Values((SeriesKey.CpuRecording, 30), (SeriesKey.Load, 0.75)));

        var history = new MetricHistory();
        int loaded = Open().LoadInto(history, _ => true);

        Assert.Equal(2, loaded);
        Assert.Equal(
            [new MetricPoint(MinutesAgo(2), 12.5), new MetricPoint(MinutesAgo(1), 30)],
            history.Read(SeriesKey.CpuRecording, Tier.Minute, 0));
        Assert.Equal(
            [new MetricPoint(MinutesAgo(2), null), new MetricPoint(MinutesAgo(1), 0.75)],
            history.Read(SeriesKey.Load, Tier.Minute, 0));
    }

    [Fact]
    public void A_torn_last_record_is_cut_and_the_rest_kept()
    {
        HistoryFile file = Open();
        for (int n = 3; n >= 1; n--)
        {
            file.Append(MinutesAgo(n), Values((SeriesKey.CpuRecording, n)));
        }

        long recordLength = new FileInfo(FilePath).Length / 3;
        using (var stream = new FileStream(FilePath, FileMode.Open))
        {
            stream.SetLength(stream.Length - 5);
        }

        var history = new MetricHistory();
        int loaded = Open().LoadInto(history, _ => true);

        Assert.Equal(2, loaded);
        Assert.Equal(2 * recordLength, new FileInfo(FilePath).Length);
        Assert.Equal(
            [new MetricPoint(MinutesAgo(3), 3), new MetricPoint(MinutesAgo(2), 2)],
            history.Read(SeriesKey.CpuRecording, Tier.Minute, 0));
    }

    [Fact]
    public void A_bad_checksum_ends_the_load()
    {
        HistoryFile file = Open();
        for (int n = 3; n >= 1; n--)
        {
            file.Append(MinutesAgo(n), Values((SeriesKey.CpuRecording, n)));
        }

        byte[] bytes = File.ReadAllBytes(FilePath);
        int recordLength = bytes.Length / 3;
        bytes[recordLength + recordLength - 6] ^= 0xFF; // a byte of the second record's value
        File.WriteAllBytes(FilePath, bytes);

        var history = new MetricHistory();
        int loaded = Open().LoadInto(history, _ => true);

        Assert.Equal(1, loaded);
        Assert.Equal(recordLength, new FileInfo(FilePath).Length);
        Assert.Equal([new MetricPoint(MinutesAgo(3), 3)], history.Read(SeriesKey.CpuRecording, Tier.Minute, 0));
    }

    [Fact]
    public void Series_of_removed_cameras_are_not_loaded()
    {
        Open().Append(MinutesAgo(1), Values(("cam.gone.drops", 4), ("cam.here.drops", 1), (SeriesKey.CpuRecording, 20)));

        var history = new MetricHistory();
        int loaded = Open().LoadInto(history, key => !key.StartsWith("cam.gone.", StringComparison.Ordinal));

        Assert.Equal(1, loaded);
        Assert.Empty(history.Read("cam.gone.drops", Tier.Minute, 0));
        Assert.Equal([new MetricPoint(MinutesAgo(1), 1)], history.Read("cam.here.drops", Tier.Minute, 0));
        Assert.Equal([new MetricPoint(MinutesAgo(1), 20)], history.Read(SeriesKey.CpuRecording, Tier.Minute, 0));
    }

    [Fact]
    public void Compacting_keeps_seven_days()
    {
        long eightDaysAgo = MinutesAgo(8 * 24 * 60);
        long oneDayAgo = MinutesAgo(24 * 60);
        HistoryFile file = Open();
        file.Append(eightDaysAgo, Values((SeriesKey.CpuRecording, 8)));
        file.Append(oneDayAgo, Values((SeriesKey.CpuRecording, 1)));

        file.Compact();

        var history = new MetricHistory();
        int loaded = Open().LoadInto(history, _ => true);

        Assert.Equal(1, loaded);
        Assert.Equal([new MetricPoint(oneDayAgo, 1)], history.Read(SeriesKey.CpuRecording, Tier.Minute, 0));
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void A_missing_file_loads_nothing()
    {
        Assert.Equal(0, Open().LoadInto(new MetricHistory(), _ => true));
    }
}
