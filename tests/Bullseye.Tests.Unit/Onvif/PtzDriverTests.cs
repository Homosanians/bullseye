using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Onvif;

/// <summary>The PTZ driver against the simulated camera's PTZ, in memory.</summary>
public class PtzDriverTests
{
    private static readonly Uri DeviceService = new("http://192.0.2.10:8581/onvif/device_service");

    private static async Task<OnvifPtz?> OpenAsync(SimulatedCamera camera)
    {
        var responder = new OnvifResponder(camera, TimeProvider.System);
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), DeviceService, TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials("viewer", "sim-password");
        return await client.OpenPtzAsync("main", CancellationToken.None);
    }

    private static async Task SettleAsync(OnvifPtz ptz)
    {
        for (int i = 0; i < 100 && (await ptz.GetStatusAsync(CancellationToken.None)).Moving; i++)
        {
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_camera_without_a_ptz_service_has_no_ptz()
    {
        Assert.Null(await OpenAsync(SimulatedCamera.Cam1));
    }

    [Fact]
    public async Task A_camera_with_ptz_gives_its_node()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzFull))!;

        Assert.Equal("main", ptz.ProfileToken);
        Assert.Equal(8, ptz.Node.MaxPresets);
        Assert.True(ptz.Node.HomeSupported);
        Assert.True(ptz.Node.CanAbsolute);
        Assert.True(ptz.Node.HasFovPanTilt);
    }

    [Fact]
    public async Task A_continuous_move_changes_the_position_and_a_stop_ends_it()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzFull))!;
        PtzPosition before = (await ptz.GetStatusAsync(CancellationToken.None)).Position!.Value;

        await ptz.ContinuousMoveAsync(1, 0, 0, TimeSpan.FromSeconds(1), CancellationToken.None);
        await Task.Delay(200);
        await ptz.StopAsync(true, true, CancellationToken.None);
        PtzStatus after = await ptz.GetStatusAsync(CancellationToken.None);
        await Task.Delay(100);
        PtzStatus later = await ptz.GetStatusAsync(CancellationToken.None);

        Assert.True(after.Position!.Value.Pan > before.Pan);
        Assert.False(after.Moving);
        Assert.Equal(after.Position, later.Position);
    }

    [Fact]
    public async Task An_absolute_move_reaches_its_target_and_is_reported_moving_on_the_way()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzFull))!;

        await ptz.AbsoluteMoveAsync(new PtzPosition(-0.8, 0.4, 0.5), CancellationToken.None);
        bool movingAtFirst = (await ptz.GetStatusAsync(CancellationToken.None)).Moving;
        await SettleAsync(ptz);
        PtzPosition reached = (await ptz.GetStatusAsync(CancellationToken.None)).Position!.Value;

        Assert.True(movingAtFirst);
        Assert.Equal(-0.8, reached.Pan!.Value, 3);
        Assert.Equal(0.4, reached.Tilt!.Value, 3);
        Assert.Equal(0.5, reached.Zoom!.Value, 3);
    }

    [Fact]
    public async Task A_relative_move_in_the_field_of_view_space_moves_by_a_share_of_the_picture()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzFull))!;
        await ptz.AbsoluteMoveAsync(new PtzPosition(0, 0, 0), CancellationToken.None);
        await SettleAsync(ptz);

        await ptz.RelativeMoveAsync(new PtzRelativeMove(20, 0, null, Fov: true), CancellationToken.None);
        await SettleAsync(ptz);

        Assert.Equal(0.1, (await ptz.GetStatusAsync(CancellationToken.None)).Position!.Value.Pan!.Value, 3);
    }

    [Fact]
    public async Task A_saved_preset_is_listed_and_goes_back_and_a_removed_one_is_gone()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzFull))!;
        await ptz.AbsoluteMoveAsync(new PtzPosition(0.1, 0.1, 0), CancellationToken.None);
        await SettleAsync(ptz);

        string token = (await ptz.SetPresetAsync("Porch", null, CancellationToken.None))!;
        await ptz.AbsoluteMoveAsync(new PtzPosition(-0.9, 0, 0), CancellationToken.None);
        await SettleAsync(ptz);
        await ptz.GotoPresetAsync(token, CancellationToken.None);
        await SettleAsync(ptz);

        IReadOnlyList<PtzPreset> listed = await ptz.GetPresetsAsync(CancellationToken.None);
        Assert.Equal("Porch", listed.Single(preset => preset.Token == token).Name);
        Assert.Equal(0.1, (await ptz.GetStatusAsync(CancellationToken.None)).Position!.Value.Pan!.Value, 3);
        await ptz.RemovePresetAsync(token, CancellationToken.None);
        Assert.DoesNotContain(await ptz.GetPresetsAsync(CancellationToken.None), preset => preset.Token == token);
    }

    [Fact]
    public async Task A_camera_with_fixed_slots_keeps_its_own_name_for_a_preset()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzFixedSlots))!;

        string token = (await ptz.SetPresetAsync("Front gate", null, CancellationToken.None))!;

        Assert.Equal($"Preset{token.PadLeft(3, '0')}", (await ptz.GetPresetsAsync(CancellationToken.None)).Single(preset => preset.Token == token).Name);
    }

    [Fact]
    public async Task A_new_token_is_taken_as_a_new_slot_and_the_camera_never_picks_a_number_already_used()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzFull))!;

        string? given = await ptz.SetPresetAsync("Porch", "3", CancellationToken.None);
        string? picked = await ptz.SetPresetAsync("Shed", null, CancellationToken.None);

        IReadOnlyList<PtzPreset> listed = await ptz.GetPresetsAsync(CancellationToken.None);
        Assert.Equal("3", given);
        Assert.Equal("4", picked);
        Assert.Equal(("Porch", "Shed"), (listed.Single(preset => preset.Token == "3").Name, listed.Single(preset => preset.Token == "4").Name));
    }

    [Fact]
    public async Task A_camera_that_refuses_new_slot_tokens_answers_with_a_fault_and_still_takes_one_it_picks()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { RefusesNewSlotTokens = true } }))!;

        OnvifException refused = await Assert.ThrowsAsync<OnvifException>(() => ptz.SetPresetAsync("Porch", "7", CancellationToken.None));
        string? picked = await ptz.SetPresetAsync("Porch", null, CancellationToken.None);
        string? over = await ptz.SetPresetAsync("Door", "1", CancellationToken.None);

        Assert.Equal(OnvifFailure.Fault, refused.Failure);
        Assert.Equal("3", picked);
        Assert.Equal("1", over);
        Assert.DoesNotContain(await ptz.GetPresetsAsync(CancellationToken.None), preset => preset.Token == "7");
    }

    [Fact]
    public async Task A_camera_that_reports_no_position_gives_none_and_refuses_an_absolute_move()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzBlind))!;

        Assert.Null((await ptz.GetStatusAsync(CancellationToken.None)).Position);
        Assert.False(ptz.Node.CanAbsolute);
        OnvifException refused = await Assert.ThrowsAsync<OnvifException>(() => ptz.AbsoluteMoveAsync(new PtzPosition(0, 0, 0), CancellationToken.None));
        Assert.Equal(OnvifFailure.Fault, refused.Failure);
    }

    [Fact]
    public async Task A_camera_whose_home_does_nothing_stays_where_it_is()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzHomeLies))!;
        await ptz.AbsoluteMoveAsync(new PtzPosition(0.7, 0.7, 0), CancellationToken.None);
        await SettleAsync(ptz);

        await ptz.GotoHomeAsync(CancellationToken.None);
        await SettleAsync(ptz);

        Assert.True(ptz.Node.HomeSupported);
        Assert.Equal(0.7, (await ptz.GetStatusAsync(CancellationToken.None)).Position!.Value.Pan!.Value, 3);
    }

    [Fact]
    public async Task A_camera_that_refuses_presets_answers_with_a_fault_and_no_word_of_its_own_reaches_the_message()
    {
        using OnvifPtz ptz = (await OpenAsync(SimulatedCamera.PtzReadOnly))!;

        OnvifException refused = await Assert.ThrowsAsync<OnvifException>(() => ptz.SetPresetAsync("x", null, CancellationToken.None));

        Assert.Equal(OnvifFailure.Fault, refused.Failure);
        Assert.DoesNotContain("saved", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fault_is_not_taken_for_a_missing_ptz_when_the_login_is_wrong()
    {
        var responder = new OnvifResponder(SimulatedCamera.PtzFull, TimeProvider.System);
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), DeviceService, TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials("viewer", "wrong");

        OnvifException error = await Assert.ThrowsAsync<OnvifException>(() => client.OpenPtzAsync("main", CancellationToken.None));

        Assert.True(error.IsLoginRefused);
    }
}
