using System.Text.Json;
using Bullseye.Control.Domain.Events;

namespace Bullseye.Tests.Unit.Control;

public class StillMomentTests
{
    private static readonly string VectorsPath = Path.Combine(AppContext.BaseDirectory, "Control", "stillMoment.vectors.json");

    public static TheoryData<string> VectorNames()
    {
        var names = new TheoryData<string>();
        foreach (JsonElement vector in Vectors())
        {
            names.Add(vector.GetProperty("name").GetString()!);
        }

        return names;
    }

    private static List<JsonElement> Vectors()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(VectorsPath));
        return [.. document.RootElement.GetProperty("vectors").EnumerateArray().Select(vector => vector.Clone())];
    }

    [Theory]
    [MemberData(nameof(VectorNames))]
    public void The_still_moment_agrees_with_the_table_the_web_app_checks_too(string name)
    {
        JsonElement vector = Vectors().Single(one => one.GetProperty("name").GetString() == name);
        long start = vector.GetProperty("start").GetInt64();
        JsonElement end = vector.GetProperty("end");
        long? endMs = end.ValueKind == JsonValueKind.Null ? null : end.GetInt64();

        Assert.Equal(vector.GetProperty("moment").GetInt64(), StillMoment.Of(start, endMs));
    }

    [Fact]
    public void The_table_has_the_cases_that_matter()
    {
        Assert.True(Vectors().Count >= 6);
    }

    [Fact]
    public void An_event_still_is_two_seconds_after_its_start_for_dates_too()
    {
        var start = new DateTimeOffset(2026, 10, 24, 10, 0, 0, TimeSpan.Zero);

        Assert.Equal(start.AddSeconds(2).ToUnixTimeMilliseconds(), StillMoment.Of(start, start.AddMinutes(1)));
        Assert.Equal(start.AddSeconds(2).ToUnixTimeMilliseconds(), StillMoment.Of(start, null));
        Assert.Equal(start.AddMilliseconds(1500).ToUnixTimeMilliseconds(), StillMoment.Of(start, start.AddSeconds(3)));
    }
}
