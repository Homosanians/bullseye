using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;

namespace Bullseye.Tests.Unit.Control;

/// <summary>Of all that is so of a module at once, the one thing that is told: what a person has to do first.</summary>
public sealed class ModuleStatusTests
{
    private static readonly PackageManifest Said = new(
        "door_contact", "0.1.0", new ModuleWords(new Dictionary<string, string> { ["en"] = "Door contact" }), "Jane Example", TokenRights.SendEvents, []);

    private static AddedModule Module(bool allowed, bool on, bool asks, bool refused = false) => new(
        1, allowed ? Said : null, asks ? Said : null, 3, refused ? 3 : null, new Dictionary<string, ModuleWords>(), TokenRights.None, null, allowed, on, null,
        new ModuleKeyFacts("ann", "Ann", default, null, null), default, "Ann", null, null, 0, ModuleStage.Live);

    [Theory]
    [InlineData(false, true, true, true, true, "developer_mode_off")]
    [InlineData(true, false, true, false, false, "waiting")]
    [InlineData(true, false, true, true, false, "asking")]
    [InlineData(true, false, false, true, false, "asking")]
    [InlineData(true, false, true, true, true, "broken")]
    [InlineData(true, true, false, true, true, "off")]
    [InlineData(true, true, true, true, true, "broken")]
    [InlineData(true, true, true, true, false, "asking_more")]
    [InlineData(true, true, true, false, false, "not_connected")]
    public void The_first_thing_to_do_is_the_one_that_is_told(bool developerMode, bool allowed, bool on, bool asks, bool mistakes, string status) =>
        Assert.Equal(status, ModuleStatuses.NameOf(ModuleStatuses.Of(Module(allowed, on, asks), developerMode, mistakes)));

    [Fact]
    public void A_request_that_was_answered_with_Not_now_is_not_told_as_one() =>
        Assert.Equal(ModuleStatus.NotConnected, ModuleStatuses.Of(Module(true, true, true, refused: true), developerMode: true, hasMistakes: false));

    [Fact]
    public void Each_status_has_a_name_of_its_own() =>
        Assert.Equal(
            ["waiting", "broken", "asking", "connected", "asking_more", "not_connected", "over_limit", "needs_key", "off", "developer_mode_off"],
            Enum.GetValues<ModuleStatus>().Select(ModuleStatuses.NameOf));
}
