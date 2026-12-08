using Bullseye.Control.Domain.Ptz;

namespace Bullseye.Tests.Unit.Control;

/// <summary>Click-to-center, position checks, the preset merge, the self-test's decision table and the fault messages.</summary>
public class PtzDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 8, 0, 0, TimeSpan.Zero);

    private static readonly PtzRelativeSpaces Fov = new() { FovPan = new PtzSpan(-100, 100), FovTilt = new PtzSpan(-100, 100), Pan = new PtzSpan(-1, 1), Tilt = new PtzSpan(-1, 1), Zoom = new PtzSpan(-1, 1) };
    private static readonly PtzRelativeSpaces Generic = new() { Pan = new PtzSpan(-1, 1), Tilt = new PtzSpan(-1, 1), Zoom = new PtzSpan(-1, 1) };

    // ---- click to center

    [Fact]
    public void A_click_in_the_middle_moves_nothing()
    {
        PtzCenterPlan plan = PtzGeometry.Center(0.5, 0.5, null, Fov, null)!;

        Assert.Equal((0d, 0d), (plan.Pan, plan.Tilt));
    }

    [Fact]
    public void With_a_field_of_view_space_a_click_moves_by_its_offset_in_percent_of_the_picture_up_and_right_being_positive()
    {
        PtzCenterPlan plan = PtzGeometry.Center(1, 0, null, Fov, null)!;

        Assert.Equal("fov", plan.Method);
        Assert.True(plan.Fov);
        Assert.Equal((50d, 50d), (plan.Pan, plan.Tilt));
        PtzCenterPlan left = PtzGeometry.Center(0, 1, null, Fov, null)!;
        Assert.Equal((-50d, -50d), (left.Pan, left.Tilt));
    }

    [Fact]
    public void A_field_of_view_move_is_a_share_of_the_cameras_range_and_stays_inside_it()
    {
        // PTZ round 2: the range is the whole picture each way, whatever its size, so the edge of the picture is half of it.
        var spaces = Fov with { FovPan = new PtzSpan(-20, 20) };
        var lopsided = Fov with { FovPan = new PtzSpan(-5, 20) };

        Assert.Equal(10, PtzGeometry.Center(1, 0.5, null, spaces, null)!.Pan);
        Assert.Equal(-5, PtzGeometry.Center(0, 0.5, null, lopsided, null)!.Pan);
    }

    [Fact]
    public void Without_a_field_of_view_space_a_click_is_a_share_of_the_range_scaled_by_the_zoom()
    {
        PtzCenterPlan wide = PtzGeometry.Center(1, 0.5, null, Generic, 0)!;
        PtzCenterPlan zoomedIn = PtzGeometry.Center(1, 0.5, null, Generic, 1)!;

        Assert.Equal("proportional", wide.Method);
        Assert.False(wide.Fov);
        Assert.Equal(0.5 * PtzGeometry.WidePanShare * 2, wide.Pan, 9);
        Assert.Equal(wide.Pan / (1 + PtzGeometry.ZoomGain), zoomedIn.Pan, 9);
        Assert.False(wide.ZoomAssumed);
    }

    [Fact]
    public void A_proportional_move_that_did_not_know_the_zoom_says_so()
    {
        PtzCenterPlan plan = PtzGeometry.Center(0.75, 0.25, null, Generic, null)!;

        Assert.True(plan.ZoomAssumed);
        Assert.True(plan.Pan > 0);
        Assert.True(plan.Tilt > 0);
    }

    [Fact]
    public void A_zoom_step_is_a_share_of_the_zoom_space_and_is_dropped_where_the_camera_has_none()
    {
        PtzCenterPlan with = PtzGeometry.Center(0.5, 0.5, 0.25, Generic, 0)!;
        PtzCenterPlan without = PtzGeometry.Center(0.5, 0.5, 0.25, Generic with { Zoom = null }, 0)!;

        Assert.Equal(0.25, with.Zoom);
        Assert.Null(without.Zoom);
        Assert.True(without.ZoomIgnored);
        Assert.Equal(-1, PtzGeometry.Center(0.5, 0.5, -5, Generic, 0)!.Zoom);
    }

    [Theory]
    [InlineData(-0.1, 0.5)]
    [InlineData(0.5, 1.1)]
    [InlineData(double.NaN, 0.5)]
    [InlineData(0.5, double.PositiveInfinity)]
    public void A_point_outside_the_picture_is_no_click(double x, double y)
    {
        Assert.Null(PtzGeometry.Center(x, y, null, Fov, null));
    }

    [Fact]
    public void A_camera_with_no_relative_move_cannot_center()
    {
        Assert.Null(PtzGeometry.Center(0.2, 0.2, null, new PtzRelativeSpaces(), null));
    }

    // ---- positions

    [Fact]
    public void Positions_agree_within_the_tolerance_of_each_member_and_not_beyond()
    {
        var a = new PtzPoint(0.5, 0.5, 0.2);

        Assert.True(PtzGeometry.Within(a, new PtzPoint(0.52, 0.48, 0.21), 0.03, 0.02));
        Assert.False(PtzGeometry.Within(a, new PtzPoint(0.54, 0.5, 0.2), 0.03, 0.02));
        Assert.False(PtzGeometry.Within(a, new PtzPoint(0.5, 0.5, 0.25), 0.03, 0.02));
    }

    [Fact]
    public void Positions_that_share_no_member_are_not_the_same_and_a_member_only_one_reports_is_not_compared()
    {
        Assert.False(PtzGeometry.Within(new PtzPoint(null, null, 0.2), new PtzPoint(0.1, 0.1, null), 1, 1));
        Assert.True(PtzGeometry.Within(new PtzPoint(0.1, 0.1, null), new PtzPoint(0.1, 0.1, 0.9), 0.01, 0.01));
        Assert.Null(PtzGeometry.Distance(new PtzPoint(null, null, null), new PtzPoint(1, 1, 1)));
        Assert.Equal(0.4, PtzGeometry.Distance(new PtzPoint(0.1, 0.5, 0), new PtzPoint(0.5, 0.4, 0))!.Value, 9);
    }

    // ---- the preset merge

    private static StoredPreset Slot(string token, string name, bool missing = false, string? cameraName = null) =>
        new(PtzKeys.Slot(token), PtzPresetKind.Camera, name, null, cameraName ?? name, Now.AddDays(-1), missing, Now.AddDays(-2));

    [Fact]
    public void A_preset_new_to_bullseye_is_imported_under_the_cameras_name()
    {
        PresetMerge merge = PtzPresetMerge.Merge([], [new CameraPreset("3", "Preset003", new PtzPoint(0.1, 0.2, 0))], Now);

        StoredPreset imported = Assert.Single(merge.Presets);
        Assert.Equal(("slot:3", "Preset003", PtzPresetKind.Camera, false), (imported.Key, imported.Name, imported.Kind, imported.Missing));
        Assert.Equal(["slot:3"], merge.Imported);
        Assert.Equal(imported, Assert.Single(merge.Changed));
    }

    [Fact]
    public void A_nameless_camera_preset_is_imported_with_a_name_made_of_its_token()
    {
        PresetMerge merge = PtzPresetMerge.Merge([], [new CameraPreset("7", null, null), new CameraPreset("8", "  ", null)], Now);

        Assert.Equal(["Preset 7", "Preset 8"], merge.Presets.Select(preset => preset.Name));
    }

    [Fact]
    public void A_name_given_in_bullseye_is_kept_whatever_the_camera_calls_the_slot()
    {
        PresetMerge merge = PtzPresetMerge.Merge([Slot("3", "Front gate", cameraName: "Preset003")], [new CameraPreset("3", "Preset003", null)], Now);

        Assert.Equal("Front gate", Assert.Single(merge.Presets).Name);
        Assert.Empty(merge.Imported);
    }

    [Fact]
    public void A_preset_the_camera_no_longer_lists_is_marked_missing_and_keeps_its_name()
    {
        PresetMerge merge = PtzPresetMerge.Merge([Slot("3", "Front gate"), Slot("4", "Yard")], [new CameraPreset("4", "Yard", null)], Now);

        StoredPreset gone = merge.Presets.Single(preset => preset.Key == "slot:3");
        Assert.True(gone.Missing);
        Assert.Equal("Front gate", gone.Name);
        Assert.Equal(["slot:3"], merge.Vanished);
        Assert.Contains(gone, merge.Changed);
    }

    [Fact]
    public void A_missing_preset_that_returns_is_found_again_and_one_already_missing_is_not_reported_twice()
    {
        PresetMerge back = PtzPresetMerge.Merge([Slot("3", "Front gate", missing: true)], [new CameraPreset("3", "Preset003", null)], Now);
        PresetMerge still = PtzPresetMerge.Merge([Slot("3", "Front gate", missing: true)], [], Now);

        Assert.False(Assert.Single(back.Presets).Missing);
        Assert.Equal(Now, Assert.Single(back.Presets).LastSeen);
        Assert.True(Assert.Single(still.Presets).Missing);
        Assert.Empty(still.Vanished);
        Assert.Empty(still.Changed);
    }

    [Fact]
    public void Presets_are_matched_by_token_and_never_by_name()
    {
        PresetMerge merge = PtzPresetMerge.Merge([Slot("3", "Door")], [new CameraPreset("9", "Door", null)], Now);

        Assert.Equal(2, merge.Presets.Count);
        Assert.True(merge.Presets.Single(preset => preset.Key == "slot:3").Missing);
        Assert.Equal(["slot:9"], merge.Imported);
    }

    [Fact]
    public void A_stored_position_is_never_marked_missing_and_a_repeated_token_is_listed_once()
    {
        var position = new StoredPreset("pos:abc", PtzPresetKind.Position, "Porch", new PtzPoint(0.1, 0.1, 0), null, null, false, Now);

        PresetMerge merge = PtzPresetMerge.Merge([position], [new CameraPreset("1", "A", null), new CameraPreset("1", "B", null)], Now);

        Assert.Equal(2, merge.Presets.Count);
        Assert.False(merge.Presets.Single(preset => preset.Key == "pos:abc").Missing);
    }

    [Fact]
    public void A_token_this_box_will_not_keep_is_left_out()
    {
        PresetMerge merge = PtzPresetMerge.Merge([], [new CameraPreset(new string('x', 200), "Long", null), new CameraPreset("a\u0001b", "Control", null), new CameraPreset("", "Empty", null)], Now);

        Assert.Empty(merge.Presets);
    }

    [Fact]
    public void A_name_the_camera_gave_is_cleaned_of_control_characters_and_cut_to_length()
    {
        PresetMerge merge = PtzPresetMerge.Merge(
            [],
            [
                new CameraPreset("1", "Door\u0001\u0007 \n", null),
                new CameraPreset("2", new string('x', 200), null),
                new CameraPreset("3", "\u0001\u0002", null),
            ],
            Now);

        Assert.Equal(["Door", new string('x', 80), "Preset 3"], merge.Presets.OrderBy(preset => preset.Key, StringComparer.Ordinal).Select(preset => preset.Name));
        Assert.All(merge.Presets, preset => Assert.DoesNotContain(preset.CameraName!, char.IsControl));
    }

    [Theory]
    [InlineData("Front gate", "Preset003", true)]
    [InlineData("Front gate", "Front gate", false)]
    [InlineData("Front gate", " Front gate ", false)]
    [InlineData("Front gate", null, false)]
    public void A_camera_that_kept_another_name_is_noticed(string asked, string? listed, bool kept)
    {
        Assert.Equal(kept, PtzPresetMerge.CameraKeptAnotherName(asked, listed));
    }

    [Theory]
    [InlineData("slot:3", true)]
    [InlineData("pos:home", true)]
    [InlineData("slot:", false)]
    [InlineData("3", false)]
    [InlineData("other:3", false)]
    [InlineData(null, false)]
    public void A_key_is_a_slot_or_a_position(string? key, bool valid)
    {
        Assert.Equal(valid, PtzKeys.IsValid(key));
    }

    // ---- the self-test's decision table

    private static PtzSelfTestFacts Everything() => new()
    {
        ContinuousAccepted = true,
        StatusReadable = true,
        PositionChangedAfterNudge = true,
        AbsoluteAccepted = true,
        AbsoluteReached = true,
        FreeSlotAvailable = true,
        SetPresetAccepted = true,
        SavedPresetListed = true,
        SaveOverwroteExisting = false,
        GotoPresetReached = true,
        RemoveAccepted = true,
        RemovedPresetGone = true,
        TestPresetToken = "9",
        HomeClaimed = true,
        HomeAccepted = true,
        HomeReached = true,
    };

    [Fact]
    public void A_camera_that_passes_every_step_is_offered_everything()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything(), Now);

        Assert.True(result.CanMove && result.CanReportPosition && result.CanAbsolute && result.CanSavePreset && result.CanRemovePreset && result.HomeWorks);
        Assert.Empty(result.Reasons);
        Assert.Null(result.LeftoverTestPreset);
        Assert.Equal(Now, result.TestedAt);
        Assert.True(result.CanKeepPositions);
    }

    [Fact]
    public void A_camera_that_moves_but_reports_no_position_gets_slots_and_no_positions()
    {
        // Its picture saw it turn: a camera that moves is one seen to move.
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with
        {
            StatusReadable = false,
            PositionChangedAfterNudge = null,
            PictureMovedAfterNudge = true,
            AbsoluteAccepted = false,
            AbsoluteReached = null,
            GotoPresetReached = null,
            HomeReached = null,
        }, Now);

        Assert.True(result.CanMove);
        Assert.False(result.CanReportPosition);
        Assert.False(result.CanAbsolute);
        Assert.True(result.CanSavePreset);
        Assert.False(result.CanKeepPositions);
        Assert.False(result.HomeWorks);
        Assert.False(result.HomeAvailable);
        Assert.Equal("The camera does not tell where it points.", result.Reasons["canReportPosition"]);
        Assert.Equal("Going home can only be checked on a camera that reports where it points.", result.Reasons["homeWorks"]);
    }

    [Fact]
    public void A_position_that_never_changes_with_no_picture_is_not_confirmed_and_never_says_the_camera_did_not_move()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { PositionChangedAfterNudge = false }, Now);

        // A move counts only where something was seen to change (2026-12-08): a frozen position with no picture confirms nothing.
        Assert.False(result.CanMove);
        Assert.True(result.MoveUnchecked);
        Assert.True(result.NotSeenToMove);
        Assert.False(result.CanReportPosition);
        Assert.False(result.CanAbsolute);
        Assert.Contains("could not confirm", result.Reasons["canMove"], StringComparison.Ordinal);
        Assert.Contains("turn on detection", result.Reasons["canMove"], StringComparison.Ordinal);
        Assert.DoesNotContain("did not move", result.Reasons["canMove"], StringComparison.Ordinal);

        // Arrivals judged by the frozen position are not taken either way.
        Assert.True(result.CanSavePreset);
        Assert.False(result.HomeWorks);
        Assert.Contains("reports where it points", result.Reasons["homeWorks"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_camera_that_took_a_move_but_reports_no_position_and_has_no_picture_is_not_said_to_move()
    {
        // A fixed camera that announces PTZ: it takes every move, tells no position, and its picture could not be had.
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with
        {
            StatusReadable = false,
            PositionChangedAfterNudge = null,
            PictureMovedAfterNudge = null,
            MovedOnBothAxes = null,
            AbsoluteAccepted = null,
            AbsoluteReached = null,
            GotoPresetReached = null,
            HomeReached = null,
        }, Now);

        Assert.False(result.CanMove);
        Assert.True(result.MoveUnchecked);
        Assert.True(result.NotSeenToMove);
        Assert.Contains("could not confirm", result.Reasons["canMove"], StringComparison.Ordinal);
        Assert.Contains("does not report where it points", result.Reasons["canMove"], StringComparison.Ordinal);
        Assert.Contains("turn on detection", result.Reasons["canMove"], StringComparison.Ordinal);

        // Diagonal was never tried: it is said so, never passed.
        Assert.Contains("not checked", result.Reasons["canMoveDiagonally"], StringComparison.OrdinalIgnoreCase);

        // It was not moved, so it is not a camera Bullseye lost: no "no way home" and no paused zones.
        Assert.False(result.NoWayHome);
    }

    [Fact]
    public void A_camera_whose_picture_stayed_or_that_refused_the_move_is_not_seen_to_move()
    {
        PtzCapabilities stayed = PtzSelfTestDecision.Decide(Everything() with { StatusReadable = false, PositionChangedAfterNudge = null, PictureMovedAfterNudge = false, MovedOnBothAxes = null }, Now);
        PtzCapabilities refused = PtzSelfTestDecision.Decide(Everything() with { ContinuousAccepted = false, PositionChangedAfterNudge = null, MovedOnBothAxes = null }, Now);

        Assert.False(stayed.CanMove);
        Assert.False(stayed.MoveUnchecked);
        Assert.True(stayed.NotSeenToMove);
        Assert.False(refused.CanMove);
        Assert.True(refused.NotSeenToMove);
        Assert.Contains("not checked", refused.Reasons["canMoveDiagonally"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_camera_the_test_sent_no_turn_to_and_one_seen_to_move_are_not_marked_as_not_moving()
    {
        // No continuous pan in its node: the nudge was never sent, so nothing was seen either way.
        PtzCapabilities untried = PtzSelfTestDecision.Decide(Everything() with { ContinuousAccepted = null, PositionChangedAfterNudge = null }, Now);
        PtzCapabilities moved = PtzSelfTestDecision.Decide(Everything(), Now);

        Assert.False(untried.NotSeenToMove);
        Assert.False(moved.NotSeenToMove);
        Assert.False(PtzCapabilities.Untested.NotSeenToMove);
    }

    [Fact]
    public void A_frozen_position_with_a_picture_that_moved_is_a_camera_that_moves_and_does_not_report_where()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { PositionChangedAfterNudge = false, PictureMovedAfterNudge = true }, Now);

        Assert.True(result.CanMove);
        Assert.False(result.MoveUnchecked);
        Assert.False(result.CanReportPosition);
        Assert.Contains("does not change when it moves", result.Reasons["canReportPosition"], StringComparison.Ordinal);
        Assert.Contains("picture", result.Reasons["canMove"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_position_and_a_picture_that_both_stayed_are_a_camera_that_did_not_move()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { PositionChangedAfterNudge = false, PictureMovedAfterNudge = false }, Now);

        Assert.False(result.CanMove);
        Assert.Equal("The camera took a move, but neither its reported position nor its picture changed.", result.Reasons["canMove"]);
    }

    [Fact]
    public void A_camera_that_did_not_turn_on_both_axes_at_once_is_moved_one_axis_at_a_time_and_told_why()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { MovedOnBothAxes = false }, Now);

        Assert.False(result.CanMoveDiagonally);
        Assert.True(result.CanMove);
        Assert.Contains("one axis at a time", result.Reasons["canMoveDiagonally"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void A_camera_seen_to_turn_on_both_axes_or_not_tried_is_moved_diagonally(bool? moved)
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { MovedOnBothAxes = moved }, Now);

        Assert.True(result.CanMoveDiagonally);
        Assert.False(result.Reasons.ContainsKey("canMoveDiagonally"));
    }

    [Fact]
    public void A_capability_record_kept_before_the_diagonal_check_reads_back_as_moving_diagonally()
    {
        PtzCapabilities kept = System.Text.Json.JsonSerializer.Deserialize<PtzCapabilities>("{\"CanMove\":true,\"TestedAt\":\"2026-10-01T00:00:00+00:00\"}")!;

        Assert.True(kept.CanMoveDiagonally);
        Assert.True(PtzCapabilities.Untested.CanMoveDiagonally);
    }

    [Fact]
    public void A_held_move_on_both_axes_keeps_only_the_larger_and_a_tie_goes_to_pan()
    {
        Assert.Equal((0.0, -0.8), PtzGeometry.OneAxis(0.3, -0.8));
        Assert.Equal((0.6, 0.0), PtzGeometry.OneAxis(0.6, 0.2));
        Assert.Equal((0.5, 0.0), PtzGeometry.OneAxis(0.5, 0.5));
        Assert.Equal((0.0, 0.4), PtzGeometry.OneAxis(0, 0.4));
    }

    [Fact]
    public void A_camera_that_says_it_has_a_home_and_does_not_go_there_has_none_and_falls_back_to_a_stored_position()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { HomeReached = false }, Now);

        Assert.False(result.HomeWorks);
        Assert.True(result.HomeAvailable);
        Assert.Equal("The camera says it went home but did not move.", result.Reasons["homeWorks"]);
    }

    [Fact]
    public void A_camera_with_no_home_is_told_so()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { HomeClaimed = false, HomeAccepted = null, HomeReached = null }, Now);

        Assert.Equal("The camera has no home position.", result.Reasons["homeWorks"]);
    }

    [Fact]
    public void A_camera_that_refuses_to_save_gets_the_plain_message_and_nothing_is_removed()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { SetPresetAccepted = false, SavedPresetListed = null, GotoPresetReached = null, RemoveAccepted = null, RemovedPresetGone = null }, Now);

        Assert.False(result.CanSavePreset);
        Assert.False(result.CanRemovePreset);
        Assert.Equal("This camera doesn't allow saving presets.", result.Reasons["canSavePreset"]);
        Assert.Null(result.LeftoverTestPreset);
    }

    [Fact]
    public void A_camera_that_says_it_saved_and_lists_nothing_new_cannot_save()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { SavedPresetListed = false, GotoPresetReached = null, RemoveAccepted = null, RemovedPresetGone = null }, Now);

        Assert.False(result.CanSavePreset);
        Assert.Equal("The camera said it saved the preset, but the preset is not in its list.", result.Reasons["canSavePreset"]);
    }

    [Fact]
    public void A_camera_that_saves_over_an_existing_preset_is_not_trusted_to_save()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { SaveOverwroteExisting = true }, Now);

        Assert.False(result.CanSavePreset);
        Assert.False(result.CanRemovePreset);
        Assert.Contains("saved over a preset", result.Reasons["canSavePreset"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_preset_the_camera_does_not_go_back_to_is_not_a_preset_that_works()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { GotoPresetReached = false }, Now);

        Assert.False(result.CanSavePreset);
        Assert.Equal("The camera saved the preset but did not go back to it.", result.Reasons["canSavePreset"]);
    }

    [Fact]
    public void A_camera_that_cannot_remove_keeps_the_test_preset_and_the_result_names_it()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { RemoveAccepted = false, RemovedPresetGone = null }, Now);

        Assert.True(result.CanSavePreset);
        Assert.False(result.CanRemovePreset);
        Assert.Equal("9", result.LeftoverTestPreset);
        Assert.Equal("This camera doesn't allow removing presets.", result.Reasons["canRemovePreset"]);
    }

    [Fact]
    public void A_camera_that_says_it_removed_and_still_lists_the_preset_keeps_it_too()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { RemovedPresetGone = false }, Now);

        Assert.False(result.CanRemovePreset);
        Assert.Equal("9", result.LeftoverTestPreset);
    }

    [Fact]
    public void A_full_camera_is_not_tested_for_saving_and_nothing_is_overwritten()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { FreeSlotAvailable = false, SetPresetAccepted = null, SavedPresetListed = null, GotoPresetReached = null, RemoveAccepted = null, RemovedPresetGone = null, TestPresetToken = null }, Now);

        Assert.False(result.CanSavePreset);
        Assert.Contains("all in use", result.Reasons["canSavePreset"], StringComparison.Ordinal);
        Assert.Null(result.LeftoverTestPreset);
    }

    [Fact]
    public void A_camera_that_took_no_move_cannot_move()
    {
        PtzCapabilities result = PtzSelfTestDecision.Decide(Everything() with { ContinuousAccepted = false, PositionChangedAfterNudge = null }, Now);

        Assert.False(result.CanMove);
        Assert.Equal("The camera did not take a move.", result.Reasons["canMove"]);
    }

    [Fact]
    public void A_camera_nobody_tested_can_move_and_nothing_more_and_says_it_was_not_tested()
    {
        PtzCapabilities none = PtzCapabilities.Untested;

        Assert.True(none.CanMove);
        Assert.False(none.Tested);
        Assert.False(none.CanSave);
        Assert.False(none.HomeAvailable);
    }

    // ---- faults

    [Theory]
    [InlineData(PtzOperation.SavePreset, PtzFaultKind.Refused, "ptz-cannot-save-presets", "This camera doesn't allow saving presets")]
    [InlineData(PtzOperation.RemovePreset, PtzFaultKind.Refused, "ptz-unsupported", "This camera doesn't allow removing presets")]
    [InlineData(PtzOperation.GoToPreset, PtzFaultKind.Refused, "ptz-camera-refused", "The camera didn't go to the preset")]
    [InlineData(PtzOperation.GoToPreset, PtzFaultKind.Unsupported, "ptz-unsupported", "The camera didn't go to the preset")]
    [InlineData(PtzOperation.SetHome, PtzFaultKind.Refused, "ptz-camera-refused", "This camera doesn't allow setting its home position")]
    [InlineData(PtzOperation.GoHome, PtzFaultKind.Refused, "ptz-camera-refused", "The camera didn't go home")]
    [InlineData(PtzOperation.Move, PtzFaultKind.Refused, "ptz-camera-refused", "The camera didn't move")]
    [InlineData(PtzOperation.Zoom, PtzFaultKind.Refused, "ptz-camera-refused", "The camera didn't zoom")]
    [InlineData(PtzOperation.Center, PtzFaultKind.Refused, "ptz-camera-refused", "The camera didn't move to the middle of the picture")]
    [InlineData(PtzOperation.ReadPresets, PtzFaultKind.Refused, "ptz-camera-refused", "The camera's presets could not be listed")]
    [InlineData(PtzOperation.ReadStatus, PtzFaultKind.Refused, "ptz-camera-refused", "The camera doesn't tell where it points")]
    [InlineData(PtzOperation.SelfTest, PtzFaultKind.Refused, "ptz-camera-refused", "The PTZ test could not go on")]
    [InlineData(PtzOperation.SavePreset, PtzFaultKind.LoginRefused, "camera-login-refused", "The camera refused the login")]
    [InlineData(PtzOperation.Move, PtzFaultKind.Unreachable, "camera-unreachable", "The camera does not answer")]
    [InlineData(PtzOperation.SavePreset, PtzFaultKind.Unreadable, "ptz-camera-refused", "The camera's answer could not be read")]
    public void Each_fault_has_its_plain_message(PtzOperation operation, PtzFaultKind kind, string code, string title)
    {
        PtzFaultMessage message = PtzFaults.For(operation, kind);

        Assert.Equal((code, title), (message.Code, message.Title));
        Assert.False(string.IsNullOrWhiteSpace(message.Detail));
        Assert.DoesNotContain("rejected", message.Title + message.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_operation_and_every_kind_has_a_message()
    {
        foreach (PtzOperation operation in Enum.GetValues<PtzOperation>())
        {
            foreach (PtzFaultKind kind in Enum.GetValues<PtzFaultKind>())
            {
                Assert.False(string.IsNullOrWhiteSpace(PtzFaults.For(operation, kind).Title));
            }
        }
    }
}
