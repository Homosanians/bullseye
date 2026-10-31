using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Tests.Unit.Ai;

public class StationaryMemoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    private static Detection Car(Box box) => new(box, 0.9f, "vehicle", "car");

    [Fact]
    public void A_matching_box_is_absorbed_by_iou()
    {
        var memory = new StationaryMemory();
        var parked = new Box(0.2f, 0.5f, 0.4f, 0.7f);
        memory.Remember(parked, Start);

        // Shifted by 0.01 on a 0.2 box: IoU about 0.9. Shifted by 0.05: IoU 0.6, below 0.7.
        Assert.True(memory.Absorb(Car(new Box(0.21f, 0.5f, 0.41f, 0.7f)), Start.AddMinutes(1)));
        Assert.False(memory.Absorb(Car(new Box(0.25f, 0.5f, 0.45f, 0.7f)), Start.AddMinutes(1)));
        Assert.False(memory.Absorb(Car(new Box(0.6f, 0.1f, 0.8f, 0.3f)), Start.AddMinutes(1)));
        Assert.Equal(1, memory.Count);
    }

    [Fact]
    public void Boxes_unseen_for_a_day_are_forgotten()
    {
        var memory = new StationaryMemory();
        var parked = new Box(0.2f, 0.5f, 0.4f, 0.7f);
        var other = new Box(0.6f, 0.5f, 0.8f, 0.7f);
        memory.Remember(parked, Start);
        memory.Remember(other, Start);

        // Seen again after 20 hours: it stays; the other one is forgotten 24 hours after it was last seen.
        Assert.True(memory.Absorb(Car(parked), Start.AddHours(20)));
        Assert.False(memory.Absorb(Car(other), Start.AddHours(24)));
        Assert.True(memory.Absorb(Car(parked), Start.AddHours(43)));
        Assert.False(memory.Absorb(Car(parked), Start.AddHours(67)));
        Assert.Equal(0, memory.Count);
    }

    [Fact]
    public void The_memory_never_holds_more_than_sixty_four()
    {
        var memory = new StationaryMemory();
        for (int i = 0; i < 100; i++)
        {
            float x = (i % 10) / 10f, y = (i / 10) / 10f;
            memory.Remember(new Box(x, y, x + 0.05f, y + 0.05f), Start.AddSeconds(i));
        }

        Assert.Equal(StationaryMemory.Capacity, memory.Count);

        // The least recently seen went first: the first box is gone, the last one is held.
        Assert.False(memory.Absorb(Car(new Box(0f, 0f, 0.05f, 0.05f)), Start.AddSeconds(200)));
        Assert.True(memory.Absorb(Car(new Box(0.9f, 0.9f, 0.95f, 0.95f)), Start.AddSeconds(200)));

        memory.Clear();
        Assert.Equal(0, memory.Count);
    }
}
