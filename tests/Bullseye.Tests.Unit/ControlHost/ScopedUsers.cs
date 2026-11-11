using System.Net.Http.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A real user of the box, made in the account store and signed in over the API, for the tests of what each kind of user may reach.</summary>
internal sealed record ScopedUser(string Name, Role Role, Permissions Permissions, CameraScope ViewScope, CameraScope EditScope)
{
    private const string Password = "a-long-enough-password";

    /// <summary>The feature levels chosen for the user (permissions layer 1); a feature left out follows the preset.</summary>
    public IReadOnlyDictionary<string, FeatureLevel>? Features { get; init; }

    /// <summary>The same user with the cases feature at manage: the level a user needs to make and change cases.</summary>
    public ScopedUser ManagingCases() => this with { Features = new Dictionary<string, FeatureLevel>(Features ?? new Dictionary<string, FeatureLevel>()) { ["cases"] = FeatureLevel.Manage } };

    /// <summary>Every kind of user the box knows, each with the camera <c>gate</c> in view and <c>yard</c> out of it (and out of edit).</summary>
    public static IEnumerable<ScopedUser> Presets()
    {
        yield return Admin("amy");
        yield return Editor("ed", "gate");
        yield return ViewOnly("vic", "gate");
        yield return LiveOnly("ben", "gate");
        yield return Custom("cora", Permissions.Live | Permissions.Playback | Permissions.DeleteFootage, "gate");
    }

    public static ScopedUser Admin(string name) => new(name, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All);

    public static ScopedUser Editor(string name, params string[] cameras) =>
        new(name, Role.Editor, PermissionRules.DefaultFor(Role.Editor), CameraScope.NoneExcept(cameras), CameraScope.NoneExcept(cameras));

    public static ScopedUser ViewOnly(string name, params string[] cameras) =>
        new(name, Role.Viewer, PermissionRules.Preset(AccessLevel.ViewOnly), CameraScope.NoneExcept(cameras), CameraScope.None);

    public static ScopedUser LiveOnly(string name, params string[] cameras) =>
        new(name, Role.Viewer, PermissionRules.Preset(AccessLevel.LiveOnly), CameraScope.NoneExcept(cameras), CameraScope.None);

    public static ScopedUser Custom(string name, Permissions permissions, params string[] cameras) =>
        new(name, PermissionRules.RoleFor(AccessLevel.Custom, permissions), permissions, CameraScope.NoneExcept(cameras), permissions.HasFlag(Permissions.EditDeviceSettings) ? CameraScope.NoneExcept(cameras) : CameraScope.None);

    /// <summary>Makes the user in the store and signs <paramref name="client"/> in as them, choosing their own password as a first sign-in must.</summary>
    public async Task<string> SignInAsync(ControlHostFixture host, HttpClient client)
    {
        UserRecord made = host.Services.GetRequiredService<AccountStore>().CreateUser(new NewUser(Name, null, Role, Permissions, ViewScope, EditScope, Password) { Features = Features });
        (await client.PostAsJsonAsync("api/v1/session", new { username = Name, password = Password })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync("api/v1/session/password", new { currentPassword = Password, newPassword = "another-long-enough-password" })).EnsureSuccessStatusCode();
        return made.Id;
    }
}
