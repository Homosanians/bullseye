using System.Globalization;
using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Domain.LiveViews;

public static class LiveViewRules
{
    public const int MaxPages = 8;
    public const int MaxSlots = 200;
    public const int NameMax = 60;
    public const int PrivateMax = 50;
    public const int SharedMax = 50;
    public const int CycleMinSeconds = 5;
    public const int CycleMaxSeconds = 300;
    public const int CycleDefaultSeconds = 10;
    public const int OrderMax = 1000;

    /// <summary>The live view checks that need no store: shape, counts, names' length, duplicates. <paramref name="mayWatch"/> says whether a canonical id is a camera the saver may watch live (false for an unknown one too).</summary>
    public static IReadOnlyList<LiveViewFieldError> Check(LiveViewDraft draft, Func<string, bool> mayWatch)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(mayWatch);
        var errors = new List<LiveViewFieldError>();

        int nameLength = (draft.Name ?? string.Empty).Trim().Length;
        if (nameLength is 0 or > NameMax)
        {
            errors.Add(new("name", "Must be 1 to 60 characters."));
        }

        if (draft.CycleSeconds is < CycleMinSeconds or > CycleMaxSeconds)
        {
            errors.Add(new("cycle.seconds", "Must be a whole number from 5 to 300."));
        }

        IReadOnlyList<string?> slots = draft.Slots ?? [];
        if (draft.Layout == LiveViewLayout.Fixed)
        {
            LiveViewPreset? preset = null;
            if (draft.Preset is null || !LiveViewPresets.TryGet(draft.Preset, out preset!))
            {
                errors.Add(new("layout.preset", "Must be one of the presets."));
            }

            bool pagesOk = draft.Pages is >= 1 and <= MaxPages;
            if (!pagesOk)
            {
                errors.Add(new("layout.pages", "Must be a whole number from 1 to 8."));
            }

            if (preset is not null && pagesOk)
            {
                int expected = preset.SlotsPerPage * draft.Pages;
                if (slots.Count != expected)
                {
                    errors.Add(new("slots", string.Create(CultureInfo.InvariantCulture, $"Must have {expected} slots for this preset and these pages.")));
                }
            }
            else if (slots.Count > MaxSlots)
            {
                errors.Add(new("slots", "At most 200 cameras."));
            }
        }
        else
        {
            if (draft.Preset is not null)
            {
                errors.Add(new("layout.preset", "Must be one of the presets."));
            }

            if (draft.Pages != 1)
            {
                errors.Add(new("layout.pages", "Must be a whole number from 1 to 8."));
            }

            if (slots.Count > MaxSlots)
            {
                errors.Add(new("slots", "At most 200 cameras."));
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool emptyInAuto = false;
        int limit = Math.Min(slots.Count, MaxSlots);
        for (int i = 0; i < limit; i++)
        {
            string? camera = slots[i];
            if (camera is null)
            {
                emptyInAuto |= draft.Layout == LiveViewLayout.Auto;
                continue;
            }

            // The same words for malformed, unknown and hidden: nothing here tells them apart.
            if (!CameraIds.IsCanonical(camera) || !mayWatch(camera))
            {
                errors.Add(new($"slots[{i}]", "No such camera."));
            }
            else if (!seen.Add(camera))
            {
                errors.Add(new($"slots[{i}]", "This camera is already in the view."));
            }
        }

        if (emptyInAuto)
        {
            errors.Add(new("slots", "An automatic view has no empty slots."));
        }

        return errors;
    }

    /// <summary>The sharing and scope rules: hidden cameras become null in a fixed view and are left out of an automatic one.</summary>
    public static ViewerLiveView ForViewer(StoredLiveView view, Principal viewer)
    {
        ArgumentNullException.ThrowIfNull(view);
        var visible = new List<string?>(view.Slots.Count);
        foreach (string? camera in view.Slots)
        {
            bool shown = camera is not null && MayWatch(viewer, camera);
            if (shown)
            {
                visible.Add(camera);
            }
            else if (view.Layout == LiveViewLayout.Fixed)
            {
                visible.Add(null);
            }
        }

        bool mine = !view.Shared && viewer?.User?.Id is { } id && string.Equals(view.OwnerId, id, StringComparison.Ordinal);
        return new ViewerLiveView(view with { Slots = visible }, visible, mine, MayEdit(view, viewer!));
    }

    /// <summary>The owner for a private view; ChangeSystemSettings for a shared one.</summary>
    public static bool MayEdit(StoredLiveView view, Principal viewer)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (viewer?.User is null)
        {
            return false;
        }

        if (!view.Shared)
        {
            return IsOwner(view, viewer);
        }

        // A narrowed admin token must not overwrite what it cannot see.
        return AccessControl.Decide(viewer, AccessAction.ChangeSystemSettings, null).Allowed
            && view.Slots.All(camera => camera is null || MayWatch(viewer, camera));
    }

    /// <summary>Whether the viewer may read it at all (their own, or shared).</summary>
    public static bool MayRead(StoredLiveView view, Principal viewer)
    {
        ArgumentNullException.ThrowIfNull(view);
        return viewer?.User is not null && (view.Shared || IsOwner(view, viewer));
    }

    private static bool IsOwner(StoredLiveView view, Principal viewer) =>
        view.OwnerId is not null && string.Equals(view.OwnerId, viewer.User.Id, StringComparison.Ordinal);

    private static bool MayWatch(Principal? viewer, string camera) =>
        AccessControl.Decide(viewer, AccessAction.ViewLive, camera).Allowed;
}
