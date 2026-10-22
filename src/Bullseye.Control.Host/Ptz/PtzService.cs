using System.Collections.Concurrent;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;

namespace Bullseye.Control.Host.Ptz;

/// <summary>What an action came to. <paramref name="Ok"/>: the camera took it. <paramref name="Verified"/>: Bullseye then read the camera and saw it happen.</summary>
/// <param name="Note">What really happened, in plain words, whenever it is not simply "done and seen".</param>
public sealed record PtzActionResult(bool Ok, bool Verified, string Note, PtzPresetView? Preset = null, PtzPoint? Position = null, bool Superseded = false, string? Method = null);

/// <summary>A preset as the API shows it.</summary>
public sealed record PtzPresetView(string Key, string Name, string Kind, string? Token, bool Missing, string? CameraName, PtzPoint? Position, DateTimeOffset? LastSeen, bool IsHome);

/// <summary>The presets of a camera as the camera lists them now, with Bullseye's names.</summary>
public sealed record PtzPresetList(IReadOnlyList<PtzPresetView> Presets, IReadOnlyList<string> Imported, IReadOnlyList<string> Vanished);

/// <summary>What the panel may offer for a camera: only what passed the self-test, plus the read-only basics.</summary>
public sealed record PtzOffer(
    bool Move,
    bool Zoom,
    bool Center,
    bool Presets,
    bool SavePreset,
    string? SaveStorage,
    bool RemovePreset,
    bool GoHome,
    bool SetHome,
    string? HomeKind,
    bool SelfTest);

public sealed record PtzCapabilitiesView(bool HasPtz, bool Tested, PtzCapabilities Capabilities, PtzOffer Offer);

/// <summary>What deleting a preset came to: done, or held back because something uses it.</summary>
public sealed record PtzDeleteResult(PtzActionResult? Done, IReadOnlyList<PtzPresetUse> Uses);

/// <summary>The part of a model's PTZ that is known without testing. Empty to begin with: profiles are added as test cameras show the need (spec rule 5).</summary>
public sealed record PtzQuirk(bool CanSavePreset, bool CanRemovePreset);

public interface IPtzQuirkProfiles
{
    PtzQuirk? Lookup(string manufacturer, string model);
}

/// <summary>No model is known to work without a test yet.</summary>
public sealed class NoPtzQuirkProfiles : IPtzQuirkProfiles
{
    public PtzQuirk? Lookup(string manufacturer, string model) => null;
}

/// <summary>
/// A camera's PTZ for the API (spec, "PTZ"): moves through leases, presets whose names live in Bullseye and that are verified after
/// every write, and the self-test that says what the camera really does. Every answer says what really happened; nothing is reported as done
/// that was not seen.
/// <para>
/// Untested cameras (ruling for Task 65): moving, stopping, zooming, click-to-center and going to a camera's presets are offered, because
/// every PTZ camera does them and they change nothing stored on it. Saving, removing, home and stored positions are offered only after the
/// self-test passed them, or a quirk profile says the model works.
/// </para>
/// </summary>
public sealed partial class PtzService(
    CameraStore cameras,
    PtzStore store,
    PtzSessions sessions,
    PtzLeases leases,
    PtzCommandGate gate,
    PtzReadGate reads,
    IEnumerable<IPtzPresetUsers> presetUsers,
    IPtzQuirkProfiles quirks,
    PtzOptions options,
    TimeProvider time,
    ILoggerFactory loggers) : IPtzSessionEnds, IDisposable
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _scripts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Watch> _watches = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _homeMoves = new(StringComparer.Ordinal);
    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.ApiCategory);

    // ---- what the camera is and does

    /// <summary>What is offered for the camera. An untested camera is looked at live; a tested one is answered from its record.</summary>
    public Task<PtzCapabilitiesView> CapabilitiesAsync(string cameraId, CancellationToken cancellationToken)
    {
        _ = Camera(cameraId);
        return reads.ReadAsync("capabilities", cameraId, () => ReadCapabilitiesAsync(cameraId));
    }

    private async Task<PtzCapabilitiesView> ReadCapabilitiesAsync(string cameraId)
    {
        CancellationToken cancellationToken = CancellationToken.None;
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities? stored = store.Capabilities(cameraId);
        if (stored is { Node: not null })
        {
            return View(camera, true, Effective(camera, stored));
        }

        if (camera.DeviceService is null)
        {
            return View(camera, false, PtzCapabilities.Untested);
        }

        IPtz? ptz = await OpenOrNullAsync(camera, PtzOperation.ReadStatus, cancellationToken).ConfigureAwait(false);
        return ptz is null
            ? View(camera, false, PtzCapabilities.Untested)
            : View(camera, true, Effective(camera, PtzCapabilities.Untested with { Node = NodeFacts(ptz.Node) }));
    }

    private PtzCapabilities Effective(CameraRecord camera, PtzCapabilities caps)
    {
        if (!caps.Tested && quirks.Lookup(camera.Manufacturer, camera.Model) is { CanSavePreset: true } quirk)
        {
            return caps with { CanSavePreset = true, CanRemovePreset = quirk.CanRemovePreset };
        }

        return caps;
    }

    private static PtzCapabilitiesView View(CameraRecord camera, bool hasPtz, PtzCapabilities caps)
    {
        _ = camera;
        PtzNodeFacts node = caps.Node ?? new PtzNodeFacts();
        bool move = hasPtz && caps.CanMove;
        string? storage = caps.CanKeepPositions ? "position" : caps.CanSavePreset ? "camera" : null;
        string? home = caps.HomeWorks ? "camera" : caps.CanKeepPositions ? "stored" : null;
        var offer = new PtzOffer(
            Move: move && node.ContinuousPanTilt,
            Zoom: move && node.ContinuousZoom,
            Center: move && node.RelativePanTilt,
            Presets: hasPtz,
            SavePreset: hasPtz && storage is not null,
            SaveStorage: hasPtz ? storage : null,
            RemovePreset: hasPtz && caps.CanRemovePreset,
            GoHome: hasPtz && home is not null,
            SetHome: hasPtz && home is not null,
            HomeKind: hasPtz ? home : null,
            SelfTest: hasPtz);
        return new PtzCapabilitiesView(hasPtz, caps.Tested, caps, offer);
    }

    // ---- moves

    public async Task<PtzActionResult> MoveAsync(string cameraId, PtzHolder holder, double pan, double tilt, double zoom, TimeSpan timeout, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        RequireCanMove(caps);
        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.Move, cancellationToken).ConfigureAwait(false);
        PtzNode node = ptz.Node;
        if ((pan != 0 || tilt != 0) && node.ContinuousPan is null)
        {
            throw PtzProblemException.Unsupported("This camera doesn't pan or tilt on request", "It takes no continuous move.");
        }

        if (zoom != 0 && node.ContinuousZoom is null)
        {
            throw PtzProblemException.Unsupported("This camera doesn't zoom on request", "It takes no continuous zoom.");
        }

        double scaledPan = Scale(pan, node.ContinuousPan);
        double scaledTilt = Scale(tilt, node.ContinuousTilt ?? node.ContinuousPan);
        double scaledZoom = Scale(zoom, node.ContinuousZoom);
        bool sent = await SendMoveAsync(
            cameraId,
            PtzOperation.Move,
            timeout,
            token => ptz.ContinuousMoveAsync(scaledPan, scaledTilt, scaledZoom, timeout, token),
            cancellationToken).ConfigureAwait(false);
        return new PtzActionResult(true, false, sent ? "The camera was told to move. It stops by itself when the commands stop." : "A newer move took the place of this one.", Superseded: !sent);
    }

    public async Task<PtzActionResult> StopAsync(string cameraId, PtzHolder holder, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.Stop, cancellationToken).ConfigureAwait(false);
        DisarmWatchdog(cameraId);
        await SendStopAsync(cameraId, ptz, panTilt: true, zoom: true, PtzOperation.Stop, cancellationToken).ConfigureAwait(false);
        leases.Stop(cameraId, holder);
        return new PtzActionResult(true, false, "The camera was told to stop.");
    }

    public async Task<PtzActionResult> ZoomAsync(string cameraId, PtzHolder holder, double velocity, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (velocity == 0)
        {
            CameraRecord stopping = Camera(cameraId);
            await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
            IPtz stoppable = await OpenAsync(stopping, PtzOperation.Zoom, cancellationToken).ConfigureAwait(false);
            DisarmWatchdog(cameraId);
            await SendStopAsync(cameraId, stoppable, panTilt: false, zoom: true, PtzOperation.Zoom, cancellationToken).ConfigureAwait(false);
            return new PtzActionResult(true, false, "The zoom was told to stop.");
        }

        CameraRecord camera = Camera(cameraId);
        RequireCanMove(Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested));
        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.Zoom, cancellationToken).ConfigureAwait(false);
        if (ptz.Node.ContinuousZoom is null)
        {
            throw PtzProblemException.Unsupported("This camera doesn't zoom on request", "It takes no continuous zoom.");
        }

        double scaled = Scale(velocity, ptz.Node.ContinuousZoom);
        bool sent = await SendMoveAsync(cameraId, PtzOperation.Zoom, timeout, token => ptz.ContinuousMoveAsync(0, 0, scaled, timeout, token), cancellationToken).ConfigureAwait(false);
        return new PtzActionResult(true, false, sent ? "The camera was told to zoom." : "A newer move took the place of this one.", Superseded: !sent);
    }

    /// <summary>Click-to-center: <paramref name="x"/> and <paramref name="y"/> are the point of the picture, 0..1 from the top left.</summary>
    public async Task<PtzActionResult> CenterAsync(string cameraId, PtzHolder holder, double x, double y, double? zoomStep, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        RequireCanMove(caps);
        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        DisarmWatchdog(cameraId);
        IPtz ptz = await OpenAsync(camera, PtzOperation.Center, cancellationToken).ConfigureAwait(false);
        PtzNode node = ptz.Node;
        double? zoomLevel = null;
        if (caps.CanReportPosition && node.AbsoluteZoom is { Width: > 0 } zoomRange)
        {
            PtzStatus? status = await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
            if (status?.Position?.Zoom is { } zoom)
            {
                zoomLevel = (zoom - zoomRange.Min) / zoomRange.Width;
            }
        }

        PtzCenterPlan? plan = PtzGeometry.Center(x, y, zoomStep, Spaces(node), zoomLevel);
        if (plan is null)
        {
            throw PtzProblemException.Unsupported("This camera can't center on a point", "It has no relative move for pan and tilt.");
        }

        bool sent = await SendThroughGateAsync(
            cameraId,
            PtzOperation.Center,
            token => ptz.RelativeMoveAsync(new PtzRelativeMove(plan.Pan, plan.Tilt, plan.Zoom, plan.Fov), token),
            cancellationToken).ConfigureAwait(false);
        string how = plan.Fov
            ? "The move used the camera's field-of-view space."
            : plan.ZoomAssumed
                ? "The move is a calibrated share of the camera's range, taking the camera as zoomed out; how far it goes varies by camera."
                : "The move is a calibrated share of the camera's range, scaled by the zoom; how far it goes varies by camera.";
        if (plan.ZoomIgnored)
        {
            how += " This camera has no relative zoom, so the zoom step was left out.";
        }

        return new PtzActionResult(true, false, sent ? how : "A newer move took the place of this one.", Superseded: !sent, Method: plan.Method);
    }

    // ---- presets

    /// <summary>Reads the camera's presets now, merges them with Bullseye's names and keeps the result (spec rules 2 and 7).</summary>
    public Task<PtzPresetList> PresetsAsync(string cameraId, CancellationToken cancellationToken)
    {
        _ = Camera(cameraId);
        return reads.ReadAsync("presets", cameraId, () => ReadPresetsAsync(cameraId));
    }

    private async Task<PtzPresetList> ReadPresetsAsync(string cameraId)
    {
        CancellationToken cancellationToken = CancellationToken.None;
        CameraRecord camera = Camera(cameraId);
        IPtz ptz = await OpenAsync(camera, PtzOperation.ReadPresets, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<PtzPreset> listed = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);
        PresetMerge merge = PtzPresetMerge.Merge(store.Presets(cameraId), [.. listed.Select(preset => new CameraPreset(preset.Token, preset.Name, preset.Position is { } at ? Point(at) : null))], time.GetUtcNow());
        store.Save(cameraId, merge.Changed);
        return new PtzPresetList([.. merge.Presets.Select(View)], merge.Imported, merge.Vanished);
    }

    public async Task<PtzActionResult> SavePresetAsync(string cameraId, PtzHolder holder, string name, CancellationToken cancellationToken)
    {
        string clean = CleanName(name);
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        if (!caps.CanSave)
        {
            throw NotSaveable(caps);
        }

        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        using IDisposable script = await ScriptAsync(cameraId, cancellationToken).ConfigureAwait(false);
        reads.Invalidate(cameraId);
        IPtz ptz = await OpenAsync(camera, PtzOperation.SavePreset, cancellationToken).ConfigureAwait(false);
        return caps.CanKeepPositions
            ? await SavePositionAsync(cameraId, ptz, clean, cancellationToken).ConfigureAwait(false)
            : await SaveSlotAsync(cameraId, ptz, clean, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PtzActionResult> SavePositionAsync(string cameraId, IPtz ptz, string name, CancellationToken cancellationToken)
    {
        PtzStatus? first = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        PtzStatus? second = first is null ? null : await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        if (first?.Position is not { } here || second?.Position is not { } again || !PtzGeometry.Within(Point(here), Point(again), 0.01, 0.01))
        {
            return new PtzActionResult(false, false, "The camera did not hold still long enough to read where it points, so nothing was saved. Try again once it has stopped.");
        }

        var preset = new StoredPreset(PtzKeys.Position(NewId()), PtzPresetKind.Position, name, Point(again), null, null, false, time.GetUtcNow());
        store.Save(cameraId, [preset]);
        bool kept = store.Find(cameraId, preset.Key) is { } read && read.Position == preset.Position && read.Name == name;
        return new PtzActionResult(kept, kept, kept ? "Saved as a position in Bullseye. Nothing was written to the camera." : "The preset could not be read back from Bullseye's store.", View(preset), Point(again));
    }

    private async Task<PtzActionResult> SaveSlotAsync(string cameraId, IPtz ptz, string name, CancellationToken cancellationToken)
    {
        IReadOnlyList<PtzPreset> before = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);
        if (ptz.Node.MaxPresets > 0 && before.Count >= ptz.Node.MaxPresets)
        {
            throw new PtzProblemException(StatusCodes.Status422UnprocessableEntity, Problems.PtzCannotSavePresets, "This camera has no free preset slot", "All its preset slots are in use. Remove one on the camera, or in Bullseye where the camera allows it.");
        }

        PtzStatus? status = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        string? returned = await CallAsync(cameraId, PtzOperation.SavePreset, token => ptz.SetPresetAsync(name, null, token), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<PtzPreset> after = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);

        var known = before.Select(preset => preset.Token).ToHashSet(StringComparer.Ordinal);
        PtzPreset[] added = [.. after.Where(preset => !known.Contains(preset.Token))];
        if (returned is not null && known.Contains(returned))
        {
            return new PtzActionResult(false, false, $"The camera saved over the preset it calls '{NameOf(before, returned)}' instead of using a free slot. That preset now points here. Bullseye did not keep this one.");
        }

        PtzPreset? created = returned is not null ? added.FirstOrDefault(preset => preset.Token == returned) : added.Length == 1 ? added[0] : null;
        if (created is null)
        {
            return new PtzActionResult(false, false, "The camera said it saved the preset, but nothing new is in its list, so nothing was kept. Presets can be saved by position where the camera reports where it points.");
        }

        var stored = new StoredPreset(PtzKeys.Slot(created.Token), PtzPresetKind.Camera, name, created.Position is { } at ? Point(at) : status?.Position is { } here ? Point(here) : null, created.Name ?? name, time.GetUtcNow(), false, time.GetUtcNow());
        store.Save(cameraId, [stored]);

        // Go to it and look: a preset that does not take the camera back is not a preset that works.
        PtzActionResult arrived = await ArriveAtSlotAsync(cameraId, ptz, created.Token, stored.Position, cancellationToken).ConfigureAwait(false);
        string kept = PtzPresetMerge.CameraKeptAnotherName(name, created.Name) ? $" The camera calls it '{created.Name}'; Bullseye shows '{name}'." : string.Empty;
        // The save is confirmed by the list. Only a camera that goes back to somewhere else than where it was saved makes it unconfirmed.
        bool wentWrong = stored.Position is not null && arrived.Position is not null && !arrived.Verified;
        return new PtzActionResult(true, !wentWrong, $"Saved in slot {created.Token} of the camera and found in its list. {arrived.Note}{kept}", View(stored), stored.Position);
    }

    public bool RenamePreset(string cameraId, string key, string name)
    {
        _ = Camera(cameraId);
        RequireKey(key);
        bool renamed = store.Rename(cameraId, key, CleanName(name));
        reads.Invalidate(cameraId);
        return renamed;
    }

    public async Task<PtzDeleteResult> DeletePresetAsync(string cameraId, PtzHolder holder, string key, bool force, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        RequireKey(key);
        StoredPreset preset = store.Find(cameraId, key) ?? throw PtzProblemException.Missing("The preset");
        PtzPresetUse[] uses = [.. presetUsers.SelectMany(source => source.UsesOf(cameraId, key))];
        if (uses.Length > 0 && !force)
        {
            return new PtzDeleteResult(null, uses);
        }

        using IDisposable script = await ScriptAsync(cameraId, cancellationToken).ConfigureAwait(false);
        reads.Invalidate(cameraId);
        if (preset.Kind == PtzPresetKind.Position || preset.Missing)
        {
            store.Delete(cameraId, key);
            return new PtzDeleteResult(new PtzActionResult(true, store.Find(cameraId, key) is null, preset.Kind == PtzPresetKind.Position ? "Removed from Bullseye. The camera held nothing." : "Removed from Bullseye. The camera no longer had it."), uses);
        }

        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        if (!caps.CanRemovePreset)
        {
            throw PtzProblemException.Of(PtzFaults.For(PtzOperation.RemovePreset, PtzFaultKind.Unsupported));
        }

        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.RemovePreset, cancellationToken).ConfigureAwait(false);
        string token = PtzKeys.TokenOf(key)!;
        await CallAsync(cameraId, PtzOperation.RemovePreset, call => ptz.RemovePresetAsync(token, call), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<PtzPreset> after = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);
        if (after.Any(item => item.Token == token))
        {
            return new PtzDeleteResult(new PtzActionResult(false, false, "The camera said it removed the preset, but it is still in its list. It was kept in Bullseye."), uses);
        }

        store.Delete(cameraId, key);
        return new PtzDeleteResult(new PtzActionResult(true, true, "Removed from the camera, and gone from its list."), uses);
    }

    public async Task<PtzActionResult> GoToPresetAsync(string cameraId, PtzHolder holder, string key, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        RequireKey(key);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        using IDisposable script = await ScriptAsync(cameraId, cancellationToken).ConfigureAwait(false);
        DisarmWatchdog(cameraId);
        IPtz ptz = await OpenAsync(camera, PtzOperation.GoToPreset, cancellationToken).ConfigureAwait(false);

        if (PtzKeys.TokenOf(key) is { } token)
        {
            IReadOnlyList<PtzPreset> listed = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);
            PtzPreset? preset = listed.FirstOrDefault(item => item.Token == token);
            if (preset is null)
            {
                return new PtzActionResult(false, false, "The camera no longer has this preset. It may have been removed on the camera; reload the list.");
            }

            return await ArriveAtSlotAsync(cameraId, ptz, token, preset.Position is { } at ? Point(at) : null, cancellationToken).ConfigureAwait(false);
        }

        StoredPreset position = store.Find(cameraId, key) ?? throw PtzProblemException.Missing("The preset");
        if (position.Position is not { } target || !caps.CanAbsolute && !ptz.Node.CanAbsolute)
        {
            throw PtzProblemException.Unsupported("This camera can't go to a stored position", "It takes no absolute move.");
        }

        return await ArriveAtPositionAsync(cameraId, ptz, target, cancellationToken).ConfigureAwait(false);
    }

    // ---- home

    public async Task<PtzActionResult> GoHomeAsync(string cameraId, PtzHolder holder, int priority, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        await LeaseAsync(cameraId, holder, priority, cancellationToken).ConfigureAwait(false);
        using IDisposable script = await ScriptAsync(cameraId, cancellationToken).ConfigureAwait(false);
        DisarmWatchdog(cameraId);
        IPtz ptz = await OpenAsync(camera, PtzOperation.GoHome, cancellationToken).ConfigureAwait(false);
        return await GoHomeCoreAsync(cameraId, ptz, caps, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PtzActionResult> GoHomeCoreAsync(string cameraId, IPtz ptz, PtzCapabilities caps, CancellationToken cancellationToken)
    {
        if (caps.HomeWorks)
        {
            await CallAsync(cameraId, PtzOperation.GoHome, ptz.GotoHomeAsync, cancellationToken).ConfigureAwait(false);
            PtzStatus? status = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
            if (status?.Position is { } now && caps.HomePosition is { } home)
            {
                bool there = PtzGeometry.Within(Point(now), home, Tolerance(caps.Node).PanTilt, Tolerance(caps.Node).Zoom);
                return new PtzActionResult(true, there, there ? "The camera went home and is at its home position." : "The camera took the command but is not at its home position.", Position: Point(now));
            }

            return new PtzActionResult(true, false, "The camera took the command. It does not report where it points, so arrival can't be confirmed.");
        }

        if (store.Find(cameraId, PtzKeys.Home) is { Position: { } stored } && caps.CanKeepPositions)
        {
            PtzActionResult went = await ArriveAtPositionAsync(cameraId, ptz, stored, cancellationToken).ConfigureAwait(false);
            return went with { Note = "This camera's own home does not work, so Bullseye went to the home position it keeps. " + went.Note };
        }

        throw PtzProblemException.Unsupported(
            "This camera has no home position that works",
            caps.CanKeepPositions ? "Set a home position first; Bullseye will keep it." : caps.Tested ? "Its own home did not pass the test, and Bullseye can keep one only for a camera that reports where it points." : "Run the PTZ test first, which finds out whether its home works.");
    }

    /// <summary>
    /// Sets home where the camera points. Replacing a home that something depends on (the move home after idle time; later patrols and
    /// rules) needs <paramref name="force"/>, as overwriting a preset does (spec rule 6); the first home, which nothing depends on yet, does not.
    /// </summary>
    public async Task<PtzActionResult> SetHomeAsync(string cameraId, PtzHolder holder, bool force, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        if (!caps.HomeWorks && !caps.CanKeepPositions)
        {
            throw PtzProblemException.Unsupported(
                "This camera doesn't allow setting its home position",
                caps.Tested ? "Its own home did not pass the test, and Bullseye can keep one only for a camera that reports where it points." : "Run the PTZ test first, which finds out whether home works on this camera.");
        }

        if (caps.HomeWorks || store.Find(cameraId, PtzKeys.Home) is not null)
        {
            PtzPresetUse[] uses = [.. presetUsers.SelectMany(source => source.UsesOf(cameraId, PtzKeys.Home)).Where(use => use.Kind != "home")];
            if (uses.Length > 0 && !force)
            {
                throw new PtzProblemException(
                    StatusCodes.Status409Conflict,
                    Problems.PtzPresetInUse,
                    "Something uses this camera's home position",
                    "Set it anyway only if you mean to; the things listed will then go to the new place.",
                    new Dictionary<string, object?> { ["uses"] = uses.Select(use => new { kind = use.Kind, description = use.Description }).ToList() });
            }
        }

        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        using IDisposable script = await ScriptAsync(cameraId, cancellationToken).ConfigureAwait(false);
        reads.Invalidate(cameraId);
        IPtz ptz = await OpenAsync(camera, PtzOperation.SetHome, cancellationToken).ConfigureAwait(false);
        PtzStatus? settled = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        PtzPoint? here = settled?.Position is { } position ? Point(position) : null;
        if (caps.HomeWorks)
        {
            await CallAsync(cameraId, PtzOperation.SetHome, ptz.SetHomeAsync, cancellationToken).ConfigureAwait(false);
            if (here is { } remembered)
            {
                store.SaveCapabilities(cameraId, caps with { HomePosition = remembered });
            }

            return new PtzActionResult(true, false, "The camera took the new home position. Bullseye can't check it without moving the camera; use Go home to try it.", Position: here);
        }

        if (here is not { } point)
        {
            return new PtzActionResult(false, false, "The camera did not hold still long enough to read where it points, so no home position was kept.");
        }

        var home = new StoredPreset(PtzKeys.Home, PtzPresetKind.Position, "Home", point, null, null, false, time.GetUtcNow());
        store.Save(cameraId, [home]);
        bool kept = store.Find(cameraId, PtzKeys.Home)?.Position == point;
        return new PtzActionResult(kept, kept, kept ? "Bullseye keeps this position as the camera's home. Nothing was written to the camera." : "The home position could not be read back from Bullseye's store.", View(home), point);
    }

    /// <summary>The move home after idle time. Gives way to anyone who has the camera; null when there is nowhere to go.</summary>
    public async Task<PtzActionResult?> ReturnHomeAsync(string cameraId, CancellationToken cancellationToken)
    {
        PtzHolder holder = PtzHolder.System("return-home");

        // Whoever takes the camera meanwhile cancels this (see LeaseAsync), so that their command runs at once.
        using var yielding = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _homeMoves[cameraId] = yielding;
        try
        {
            PtzActionResult result = await GoHomeAsync(cameraId, holder, PtzLeases.SystemPriority, yielding.Token).ConfigureAwait(false);
            ControlLog.PtzReturnedHome(_logger, cameraId, result.Ok, result.Verified);
            return result;
        }
        catch (PtzProblemException failure) when (failure.Type != Problems.PtzBusy)
        {
            ControlLog.PtzReturnHomeFailed(_logger, cameraId, failure.Type);
            return null;
        }
        catch (OperationCanceledException) when (yielding.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            ControlLog.PtzReturnHomeFailed(_logger, cameraId, "someone took the camera");
            return null;
        }
        finally
        {
            _homeMoves.TryRemove(new KeyValuePair<string, CancellationTokenSource>(cameraId, yielding));
            leases.Release(cameraId, holder);
        }
    }

    // ---- going to a place, and looking

    private async Task<PtzActionResult> ArriveAtSlotAsync(string cameraId, IPtz ptz, string token, PtzPoint? expected, CancellationToken cancellationToken)
    {
        await CallAsync(cameraId, PtzOperation.GoToPreset, call => ptz.GotoPresetAsync(token, call), cancellationToken).ConfigureAwait(false);
        return await LookAsync(cameraId, ptz, expected, "The camera went to the preset", cancellationToken).ConfigureAwait(false);
    }

    private async Task<PtzActionResult> ArriveAtPositionAsync(string cameraId, IPtz ptz, PtzPoint target, CancellationToken cancellationToken)
    {
        await CallAsync(cameraId, PtzOperation.GoToPreset, call => ptz.AbsoluteMoveAsync(new PtzPosition(target.Pan, target.Tilt, target.Zoom), call), cancellationToken).ConfigureAwait(false);
        return await LookAsync(cameraId, ptz, target, "The camera went to the stored position", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits for the camera to stop, reads where it is, and says whether that is where it was sent.</summary>
    private async Task<PtzActionResult> LookAsync(string cameraId, IPtz ptz, PtzPoint? expected, string went, CancellationToken cancellationToken)
    {
        PtzStatus? status = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        if (status?.Position is not { } position)
        {
            return new PtzActionResult(true, false, "The camera took the command. It does not report where it points, so arrival can't be confirmed.");
        }

        PtzPoint now = Point(position);
        if (expected is not { } target)
        {
            return new PtzActionResult(true, false, "The camera took the command, but it listed no position for this preset, so arrival can't be confirmed.", Position: now);
        }

        (double panTilt, double zoom) = Tolerance(store.Capabilities(cameraId)?.Node);
        bool there = PtzGeometry.Within(now, target, panTilt, zoom);
        return new PtzActionResult(true, there, there ? $"{went} and is there." : $"The camera took the command but is not at the place it was sent to{(status.Moving ? " (it is still moving)" : string.Empty)}.", Position: now);
    }

    private async Task<PtzStatus?> SettleAsync(string cameraId, IPtz ptz, CancellationToken cancellationToken)
    {
        PtzStatus? previous = null;
        for (int attempt = 0; attempt < options.VerifyAttempts; attempt++)
        {
            PtzStatus? status = await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
            if (status is null)
            {
                return null;
            }

            bool reportsMoving = status.PanTilt != PtzMoveState.Unknown || status.Zoom != PtzMoveState.Unknown;
            if (!status.Moving && (reportsMoving || status.Position is null))
            {
                return status;
            }

            if (!status.Moving && previous?.Position is { } before && status.Position is { } now && PtzGeometry.Within(Point(before), Point(now), 0.003, 0.003))
            {
                return status;
            }

            previous = status;
            await options.Pause(options.VerifyPoll, cancellationToken).ConfigureAwait(false);
        }

        return previous;
    }

    private async Task<PtzStatus?> TryStatusAsync(string cameraId, IPtz ptz, CancellationToken cancellationToken)
    {
        try
        {
            return await CallAsync(cameraId, PtzOperation.ReadStatus, ptz.GetStatusAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (PtzProblemException failure) when (failure.Type is not (Problems.CameraLoginRefused or Problems.CameraUnreachable))
        {
            return null;
        }
    }

    // ---- plumbing

    private CameraRecord Camera(string cameraId) => cameras.Find(cameraId) ?? throw PtzProblemException.Missing("The device");

    private PtzTarget? TargetOf(CameraRecord camera)
    {
        if (camera.DeviceService is not { } deviceService)
        {
            return null;
        }

        try
        {
            CameraSecret secret = cameras.Secret(camera.Id);
            return new PtzTarget(deviceService, secret.UserName, secret.Password, camera.MainProfile);
        }
        catch (Exception error) when (error is SecretBoxException or KeyNotFoundException)
        {
            throw new PtzProblemException(StatusCodes.Status422UnprocessableEntity, Problems.CameraLoginRefused, "The camera's login cannot be opened", "Give the camera's login again in its settings.");
        }
    }

    private async Task<IPtz?> OpenOrNullAsync(CameraRecord camera, PtzOperation operation, CancellationToken cancellationToken)
    {
        PtzTarget? target = TargetOf(camera);
        if (target is null)
        {
            return null;
        }

        try
        {
            return await sessions.GetAsync(camera.Id, target, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OnvifException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            sessions.Invalidate(camera.Id);
            throw Map(error, operation);
        }
        catch (OnvifException error)
        {
            sessions.Invalidate(camera.Id);
            throw Map(error, operation);
        }
    }

    private async Task<IPtz> OpenAsync(CameraRecord camera, PtzOperation operation, CancellationToken cancellationToken) =>
        await OpenOrNullAsync(camera, operation, cancellationToken).ConfigureAwait(false)
        ?? throw PtzProblemException.Unsupported(
            camera.DeviceService is null ? "This camera has no PTZ Bullseye can use" : "This camera has no PTZ",
            camera.DeviceService is null ? "It was added by its stream addresses, so there is no ONVIF to move it with." : "It offers no PTZ service, or none of its profiles has a PTZ configuration.");

    private async Task CallAsync(string cameraId, PtzOperation operation, Func<CancellationToken, Task> call, CancellationToken cancellationToken) =>
        await CallAsync<bool>(cameraId, operation, async token =>
        {
            await call(token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);

    private async Task<T> CallAsync<T>(string cameraId, PtzOperation operation, Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(options.CallLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        try
        {
            return await call(linked.Token).ConfigureAwait(false);
        }
        catch (OnvifException error)
        {
            if (error.IsLoginRefused || error.Failure == OnvifFailure.Unreachable)
            {
                sessions.Invalidate(cameraId);
            }

            throw Map(error, operation);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sessions.Invalidate(cameraId);
            throw Map(new TimeoutException(), operation);
        }
        catch (ObjectDisposedException)
        {
            // The session was dropped under this call (another call found the camera gone): the camera is as unreachable as it was for that one.
            throw Map(new TimeoutException(), operation);
        }
    }

    private Task<bool> SendThroughGateAsync(string cameraId, PtzOperation operation, Func<CancellationToken, Task> send, CancellationToken cancellationToken) =>
        gate.RunAsync(cameraId, token => CallAsync(cameraId, operation, send, token), cancellationToken);

    /// <summary>
    /// What is known of the moves of one camera, to tell a stop that is needed from one that would catch a newer move. <see cref="Gen"/> goes up at every
    /// command that may move the camera (a continuous move arms the watchdog, a centering or preset disarms it); <see cref="StoppedGen"/> is the generation a stop was last sent for.
    /// A stop that someone else's timer or lease asks for is sent only while its generation is still the current one.
    /// </summary>
    private sealed class Watch
    {
        public Lock Gate { get; } = new();

        public long Gen { get; set; }

        public long StoppedGen { get; set; }

        public ITimer? Timer { get; set; }
    }

    private Watch WatchOf(string cameraId) => _watches.GetOrAdd(cameraId, _ => new Watch());

    private static bool Current(Watch watch, long generation)
    {
        lock (watch.Gate)
        {
            return watch.Gen == generation && watch.Gen != watch.StoppedGen;
        }
    }

    private static bool Moved(Watch watch)
    {
        lock (watch.Gate)
        {
            return watch.Gen != watch.StoppedGen;
        }
    }

    /// <summary>
    /// Sends a continuous move. A watchdog on the clock stops the camera a little after the move's own timeout unless a newer move came, so
    /// that a lost client never leaves it moving; and a move that failed or was cancelled is followed by a stop, since the camera may have taken it.
    /// Both stops are sent only if no newer command came meanwhile.
    /// </summary>
    private async Task<bool> SendMoveAsync(string cameraId, PtzOperation operation, TimeSpan timeout, Func<CancellationToken, Task> send, CancellationToken cancellationToken)
    {
        long generation = ArmWatchdog(cameraId, timeout + options.WatchdogGrace);
        Watch watch = WatchOf(cameraId);
        try
        {
            return await SendThroughGateAsync(cameraId, operation, send, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _ = StopQuietlyAsync(cameraId, () => Current(watch, generation), CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// A stop that is the camera's last word: it cancels the move in flight and waits for it a little. <paramref name="still"/>, when given, is asked just
    /// before the stop is sent, and the stop is dropped if it says no.
    /// </summary>
    private Task SendStopAsync(string cameraId, IPtz ptz, bool panTilt, bool zoom, PtzOperation operation, CancellationToken cancellationToken, Func<bool>? still = null) =>
        gate.RunUrgentAsync(
            cameraId,
            async token =>
            {
                if (still is not null && !still())
                {
                    return;
                }

                Watch watch = WatchOf(cameraId);
                long generation;
                lock (watch.Gate)
                {
                    generation = watch.Gen;
                }

                await CallAsync(cameraId, operation, call => ptz.StopAsync(panTilt, zoom, call), token).ConfigureAwait(false);
                if (panTilt && zoom)
                {
                    lock (watch.Gate)
                    {
                        watch.StoppedGen = Math.Max(watch.StoppedGen, generation);
                    }
                }
            },
            cancellationToken);

    /// <summary>
    /// Stops a camera and says nothing if it cannot: for the watchdog, for a lost lease or session, and for a move that failed. A failure is logged.
    /// With <paramref name="still"/> the stop is sent only if it still answers yes at the moment of sending.
    /// </summary>
    public async Task StopQuietlyAsync(string cameraId, Func<bool>? still = null, CancellationToken cancellationToken = default)
    {
        try
        {
            if (cameras.Find(cameraId) is not { } camera)
            {
                return;
            }

            IPtz? ptz = await OpenOrNullAsync(camera, PtzOperation.Stop, cancellationToken).ConfigureAwait(false);
            if (ptz is not null)
            {
                await SendStopAsync(cameraId, ptz, panTilt: true, zoom: true, PtzOperation.Stop, cancellationToken, still).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is PtzProblemException or OperationCanceledException)
        {
            string problem = error is PtzProblemException failure ? failure.Type : "cancelled";
            ControlLog.PtzStopFailed(_logger, cameraId, problem);
        }
    }

    /// <summary>
    /// The stop for a lease that ran out (see <see cref="PtzLeases.TakeExpired"/>): sent only if the camera was moved since it last stopped and
    /// no lease has been taken since, however long the stop waited for a move in flight.
    /// </summary>
    public Task StopExpiredAsync(string cameraId, long epoch, CancellationToken cancellationToken)
    {
        Watch watch = WatchOf(cameraId);
        return StopQuietlyAsync(cameraId, () => leases.StillExpired(cameraId, epoch) && Moved(watch), cancellationToken);
    }

    /// <summary>
    /// The person's session ended (they signed out): the cameras they hold are stopped and let go. Returns at once; the stops are made in the background
    /// with a limit of their own, a failure is logged, and the leases are let go whatever happens.
    /// </summary>
    public void SessionEnded(string userId)
    {
        PtzHolder holder = PtzHolder.Session(userId);
        string[] held = [.. leases.HeldBy(holder)];
        foreach (string cameraId in held)
        {
            DisarmWatchdog(cameraId);
        }

        if (held.Length == 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            using var limit = new CancellationTokenSource(options.CallLimit, time);
            foreach (string cameraId in held)
            {
                try
                {
                    await StopQuietlyAsync(cameraId, cancellationToken: limit.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    string kind = error.GetType().Name;
                    ControlLog.PtzStopFailed(_logger, cameraId, kind);
                }
                finally
                {
                    leases.Release(cameraId, holder);
                }
            }
        });
    }

    /// <summary>Forgets what is kept for cameras that are gone (their watchdog and their lock). Returns how many.</summary>
    public int ForgetDeletedCameras()
    {
        int forgotten = 0;
        foreach (string cameraId in _watches.Keys.Concat(_scripts.Keys).Distinct(StringComparer.Ordinal).ToList())
        {
            if (cameras.Find(cameraId) is not null)
            {
                continue;
            }

            if (_watches.TryRemove(cameraId, out Watch? watch))
            {
                lock (watch.Gate)
                {
                    watch.Timer?.Dispose();
                    watch.Timer = null;
                }
            }

            _scripts.TryRemove(cameraId, out _);
            forgotten++;
        }

        return forgotten;
    }

    /// <summary>How many cameras have a watchdog, for tests.</summary>
    public int WatchedCameras => _watches.Count;

    private long ArmWatchdog(string cameraId, TimeSpan after)
    {
        Watch watch = WatchOf(cameraId);
        lock (watch.Gate)
        {
            watch.Gen++;
            long generation = watch.Gen;
            watch.Timer?.Dispose();
            watch.Timer = time.CreateTimer(_ => _ = StopQuietlyAsync(cameraId, () => Current(watch, generation), CancellationToken.None), null, after, Timeout.InfiniteTimeSpan);
            return generation;
        }
    }

    /// <summary>A command that is not a continuous move may move the camera: the watchdog of the last move stands down, and the generation goes up.</summary>
    private void DisarmWatchdog(string cameraId)
    {
        Watch watch = WatchOf(cameraId);
        lock (watch.Gate)
        {
            watch.Gen++;
            watch.Timer?.Dispose();
            watch.Timer = null;
        }
    }

    public void Dispose()
    {
        foreach (Watch watch in _watches.Values)
        {
            lock (watch.Gate)
            {
                watch.Timer?.Dispose();
                watch.Timer = null;
            }
        }

        foreach (CancellationTokenSource moving in _homeMoves.Values)
        {
            moving.Cancel();
        }
    }


    /// <summary>A failure of the camera in this box's own words. What the camera wrote is never in it.</summary>
    internal static PtzProblemException Map(Exception error, PtzOperation operation)
    {
        PtzFaultKind kind = error switch
        {
            OnvifException { IsLoginRefused: true } => PtzFaultKind.LoginRefused,
            OnvifException { Failure: OnvifFailure.Unreachable } => PtzFaultKind.Unreachable,
            OnvifException { Failure: OnvifFailure.UnreadableReply or OnvifFailure.Other } => PtzFaultKind.Unreadable,
            OnvifException exception when SaysUnsupported(exception) => PtzFaultKind.Unsupported,
            OnvifException => PtzFaultKind.Refused,
            _ => PtzFaultKind.Unreachable,
        };
        return PtzProblemException.Of(PtzFaults.For(operation, kind));
    }

    private static bool SaysUnsupported(OnvifException error)
    {
        if (error.HttpStatus is 404 or 405 or 501)
        {
            return true;
        }

        string code = error.FaultCode ?? string.Empty;
        int colon = code.LastIndexOf(':');
        string name = colon >= 0 ? code[(colon + 1)..] : code;
        return name.Equals("ActionNotSupported", StringComparison.OrdinalIgnoreCase) || name.Equals("UnknownAction", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Takes or renews the lease. A person who takes the camera from the box's own move home cancels that move and has the camera stopped
    /// before their command goes on, so that the stop cannot catch their move.
    /// </summary>
    private async Task<PtzLease> LeaseAsync(string cameraId, PtzHolder holder, int priority, CancellationToken cancellationToken, TimeSpan? timeToLive = null)
    {
        PtzLeaseResult result = leases.TryAcquire(cameraId, holder, priority, timeToLive ?? PtzLeases.ManualTimeToLive);
        if (result.Granted)
        {
            if (result.Replaced is { Holder.Kind: PtzHolderKind.System } && holder.Kind != PtzHolderKind.System)
            {
                if (_homeMoves.TryGetValue(cameraId, out CancellationTokenSource? moving))
                {
                    await moving.CancelAsync().ConfigureAwait(false);
                }

                await StopQuietlyAsync(cameraId, cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            return result.Lease!;
        }

        PtzLease held = result.Held!;
        int seconds = Math.Max(1, (int)Math.Ceiling((held.ExpiresAt - time.GetUtcNow()).TotalSeconds));
        string by = held.Holder.Kind switch
        {
            PtzHolderKind.Session => "person",
            PtzHolderKind.Rule => "rule",
            _ => "system",
        };
        string title = held.Holder.Kind switch
        {
            PtzHolderKind.Session => "Someone else is controlling this camera",
            PtzHolderKind.Rule => "A rule is controlling this camera",
            _ => "The box is moving this camera",
        };
        throw new PtzProblemException(
            StatusCodes.Status409Conflict,
            Problems.PtzBusy,
            title,
            $"Try again in {seconds} second{(seconds == 1 ? string.Empty : "s")}, or when they let go.",
            new Dictionary<string, object?> { ["heldBy"] = by, ["retryAfterSeconds"] = seconds });
    }

    /// <summary>One multi-step action at a time on a camera. A new one waits a few seconds for the one in progress (the box's own move home gives way to it).</summary>
    private async Task<Releaser> ScriptAsync(string cameraId, CancellationToken cancellationToken)
    {
        SemaphoreSlim semaphore = _scripts.GetOrAdd(cameraId, _ => new SemaphoreSlim(1, 1));
        if (!await semaphore.WaitAsync(options.ScriptWait, cancellationToken).ConfigureAwait(false))
        {
            throw new PtzProblemException(StatusCodes.Status409Conflict, Problems.PtzBusy, "Another PTZ action is running on this camera", "Wait for it to finish, then try again.", new Dictionary<string, object?> { ["heldBy"] = "system", ["retryAfterSeconds"] = 5 });
        }

        return new Releaser(semaphore);
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose() => semaphore.Release();
    }

    private static void RequireCanMove(PtzCapabilities caps)
    {
        if (!caps.CanMove)
        {
            throw PtzProblemException.Unsupported("This camera doesn't move on request", caps.Reasons.GetValueOrDefault("canMove") ?? "It did not pass the PTZ test.");
        }
    }

    private static PtzProblemException NotSaveable(PtzCapabilities caps) => new(
        StatusCodes.Status422UnprocessableEntity,
        Problems.PtzCannotSavePresets,
        "This camera doesn't allow saving presets",
        caps.Tested
            ? caps.Reasons.GetValueOrDefault("canSavePreset") ?? "It did not pass the PTZ test for saving."
            : "Run the PTZ test first. It finds out whether this camera can save presets, and presets are saved only on cameras that passed.");

    private static void RequireKey(string key)
    {
        if (!PtzKeys.IsValid(key))
        {
            throw PtzProblemException.Missing("The preset");
        }
    }

    private static string CleanName(string? name)
    {
        string clean = (name ?? string.Empty).Trim();
        if (clean.Length is 0 or > 80 || clean.Any(char.IsControl))
        {
            throw PtzProblemException.Invalid("name", "The name is 1 to 80 characters.");
        }

        return clean;
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..10];

    private static string NameOf(IReadOnlyList<PtzPreset> presets, string token) => presets.FirstOrDefault(item => item.Token == token)?.Name ?? token;

    private static double Scale(double velocity, PtzRange? range) =>
        range is not { } space ? 0 : velocity >= 0 ? velocity * space.Max : -velocity * space.Min;

    private static (double PanTilt, double Zoom) Tolerance(PtzNodeFacts? node) =>
        ((node?.AbsolutePanWidth ?? 2) * 0.02, (node?.AbsoluteZoomWidth ?? 1) * 0.02);

    private static PtzPoint Point(PtzPosition position) => new(position.Pan, position.Tilt, position.Zoom);

    private static PtzRelativeSpaces Spaces(PtzNode node) => new()
    {
        FovPan = Span(node.FovPan),
        FovTilt = Span(node.FovTilt),
        FovZoom = Span(node.FovZoom),
        Pan = Span(node.RelativePan),
        Tilt = Span(node.RelativeTilt),
        Zoom = Span(node.RelativeZoom),
    };

    private static PtzSpan? Span(PtzRange? range) => range is { } value ? new PtzSpan(value.Min, value.Max) : null;

    internal static PtzNodeFacts NodeFacts(PtzNode node) => new()
    {
        ContinuousPanTilt = node.ContinuousPan is not null && node.ContinuousTilt is not null,
        ContinuousZoom = node.ContinuousZoom is not null,
        RelativePanTilt = node.CanRelativePanTilt,
        RelativeFov = node.HasFovPanTilt,
        RelativeZoom = node.RelativeZoom is not null || node.FovZoom is not null,
        Absolute = node.CanAbsolute,
        MaxPresets = node.MaxPresets,
        HomeClaimed = node.HomeSupported,
        AbsolutePanWidth = node.AbsolutePan?.Width,
        AbsoluteZoomWidth = node.AbsoluteZoom?.Width,
    };

    private static PtzPresetView View(StoredPreset preset) => new(
        preset.Key,
        preset.Name,
        preset.Kind == PtzPresetKind.Camera ? "camera" : "position",
        PtzKeys.TokenOf(preset.Key),
        preset.Missing,
        preset.CameraName is { } cameraName && cameraName != preset.Name ? cameraName : null,
        preset.Position,
        preset.LastSeen,
        preset.Key == PtzKeys.Home);
}
