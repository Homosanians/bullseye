using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Host.Updates;

/// <summary>One ended update from the updater's history: its id, how it ended, its versions, whether the schedule asked, and when.</summary>
public sealed record UpdateOutcome(string Id, string State, string? From, string? To, bool Automatic, DateTimeOffset? At);

/// <summary>The automatic update's window and what it may install (release plumbing, Task 10; spec D2-e).</summary>
public static class UpdateWindow
{
    public static bool IsOpen(DateTimeOffset now, TimeZoneInfo zone, TimeOnly start) => throw new NotImplementedException();

    public static DateTimeOffset? OpenedAt(DateTimeOffset now, TimeZoneInfo zone, TimeOnly start) => throw new NotImplementedException();

    public static bool MayAutoInstall(UpdateOfferModel offer, UpdateChannel channel, IReadOnlyList<UpdateOutcome> history) => throw new NotImplementedException();
}
