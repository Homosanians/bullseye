using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Whose rule decides who reads what a filter names: the module it is of, or, once that module is gone, every module that offers the condition.
/// Names are synthetic.
/// </summary>
public sealed class FilterReadingTests
{
    private static readonly string[] Cameras = ["gate", "yard", "hall"];

    /// <summary>Someone who watches every camera and views plates, and faces only when <paramref name="faces"/>.</summary>
    private static Principal Viewer(ControlHostFixture host, bool faces) =>
        new(host.Services.GetRequiredService<AccountStore>().CreateUser(new NewUser("vic", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.All, CameraScope.None, "a-long-enough-password")
        {
            Features = new Dictionary<string, FeatureLevel> { ["plates"] = FeatureLevel.View, ["faces"] = faces ? FeatureLevel.View : FeatureLevel.None },
        }).ToAccessUser());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_a_module_that_is_gone_knew_is_read_only_by_who_views_every_module_that_offers_the_like(bool faces)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string known = host.Services.GetRequiredService<IdentityStore>().Create("gone", "person", "Person A", "admin").Id;
        string list = host.Services.GetRequiredService<ListStore>().Create("gone", "Staff")!.Id;
        Principal who = Viewer(host, faces);
        FilterReading reading = FilterReading.Of(host.Services);

        Assert.Equal(faces, reading.ReadsNamed(who, known, "gate"));
        Assert.Equal(faces, reading.ReadsList(who, list, "gate"));
    }

    [Fact]
    public async Task Whose_a_known_thing_is_is_asked_once_for_all_the_cameras()
    {
        // Deleted while the cameras are gone through, it is still read by the one rule it was of, on each of them.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        IdentityStore identities = host.Services.GetRequiredService<IdentityStore>();
        string van = identities.Create("plates", "plate", "Grey van", "admin").Id;
        var rule = new DeletesWhenAsked(() => identities.Delete(van));
        var reading = new FilterReading(host.Services.GetRequiredService<ModuleRegistry>(), new ListReaders([rule]), host.Services.GetRequiredService<ListStore>(), identities);
        var conditions = new FilterConditions([new IdentityMatchCondition([van])]);

        FilterConditions theirs = reading.Within(conditions, Viewer(host, faces: false), Cameras);

        Assert.Equal(Cameras.Length, rule.Asked);
        Assert.Same(conditions, theirs);
    }

    private sealed class DeletesWhenAsked(Action delete) : IListReaders
    {
        public int Asked { get; private set; }

        public string ModuleId => "plates";

        public bool MayRead(Principal? who, string? cameraId)
        {
            if (Asked++ == 0)
            {
                delete();
            }

            return true;
        }

        public bool Shows(Principal? who, string identityId) => true;
    }
}
