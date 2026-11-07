using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The retired <c>events.counted</c> on a test's box (F8 item 7): what it held when the box took it, as the old paths read it until the camera
/// alarms conversion. A test of those paths holds the conversion back (<see cref="Held"/>) and sets the lists here.
/// </summary>
internal static class CountedBox
{
    /// <summary>Registers the choice that holds the camera alarms conversion back.</summary>
    public static void Held(IServiceCollection services) => services.AddSingleton(new CameraAlarmsChoice(Hold: true));

    /// <summary>Sets what <c>events.counted</c> held: the global list (null, the defaults) and each camera's own.</summary>
    public static void Set(IServiceProvider services, IReadOnlyList<CountedEvent>? global, IReadOnlyDictionary<string, IReadOnlyList<CountedEvent>>? cameras = null)
    {
        var lists = new CountedLists(global, cameras ?? new Dictionary<string, IReadOnlyList<CountedEvent>>(StringComparer.Ordinal));
        services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            Switchover.Meta(connection, transaction, CountedLists.MetaKey, lists.ToJson());
            return 0;
        });
        services.GetRequiredService<SettingsStore>().ForgetCountedBefore();
    }

    /// <summary>One camera's own list.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<CountedEvent>> Own(string camera, params CountedEvent[] list) =>
        new Dictionary<string, IReadOnlyList<CountedEvent>>(StringComparer.Ordinal) { [camera] = list };
}
