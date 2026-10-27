namespace Bullseye.Control.Domain.LiveViews;

/// <summary>A view as stored. Slots has one entry per slot for a fixed view (null for empty) and the cameras in order for an automatic one.</summary>
public sealed record StoredLiveView(
    string Id,
    string? OwnerId,
    string? OwnerName,
    string Name,
    bool Shared,
    LiveViewLayout Layout,
    string? Preset,
    int Pages,
    IReadOnlyList<string?> Slots,
    bool Cycle,
    int CycleSeconds,
    long Revision,
    DateTimeOffset UpdatedAt);

/// <summary>A view as one viewer may see it (D6). <paramref name="View"/> carries the same slots as <paramref name="Slots"/>, so it leaks no hidden camera.</summary>
public sealed record ViewerLiveView(StoredLiveView View, IReadOnlyList<string?> Slots, bool Mine, bool MayEdit);

public sealed record LiveViewDraft(
    string? Name,
    bool Shared,
    LiveViewLayout Layout,
    string? Preset,
    int Pages,
    IReadOnlyList<string?> Slots,
    bool Cycle,
    int CycleSeconds);

public sealed record LiveViewFieldError(string Field, string Message);
