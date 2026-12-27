using System.Globalization;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// How long each part of the host took to stop, so that a stop out of order can say which part held it. The host stops its hosted
/// services one after another, the last registered first, and says nothing of them: a mark between each two notes the time as the stop
/// passes it. A mark does nothing else, and the services themselves stay as they were registered.
/// </summary>
internal sealed class StopTimes(TimeProvider time)
{
    /// <summary>A part that took less than this held nothing up.</summary>
    private static readonly TimeSpan Worth = TimeSpan.FromSeconds(0.1);

    /// <summary>The framework's own hosted service that runs the web server. It is not public, so it is known by its name.</summary>
    private const string WebServerService = "GenericWebHostService";

    private long? _began;
    private long? _told;

    /// <summary>Puts a mark before the first hosted service and after each one. Called when every service is registered.</summary>
    public static void AddTo(IServiceCollection services)
    {
        services.TryAddSingleton<StopTimes>();
        for (int at = services.Count - 1, first = FirstHosted(services); first >= 0 && at >= first; at--)
        {
            if (IsHosted(services[at]))
            {
                services.Insert(at + 1, NewMark());
                if (at == first)
                {
                    services.Insert(at, NewMark());
                }
            }
        }
    }

    /// <summary>Notes when those who listen for the stop have been told. Called before anybody else listens: the last to listen is told first.</summary>
    public void ListenFirst(IHostApplicationLifetime lifetime) => lifetime.ApplicationStopping.Register(() => _told = time.GetTimestamp());

    /// <summary>Notes when the stop begins. Called right before the wait for it.</summary>
    public void ListenLast(IHostApplicationLifetime lifetime) => lifetime.ApplicationStopping.Register(() => _began = time.GetTimestamp());

    /// <summary>
    /// Whether the stop used up the time it has. The host does not say so itself: most parts give up without an error when their time is up.
    /// </summary>
    public bool RanOut(TimeSpan allowed) => _began is { } began && time.GetElapsedTime(began) >= allowed - Worth;

    /// <summary>The parts that took long, the longest first, in words for the log.</summary>
    public string Longest(IEnumerable<IHostedService> services)
    {
        var parts = new List<(string Name, TimeSpan Took)>();
        long? since = null;
        if (_began is { } began && _told is { } told)
        {
            parts.Add(("stop callbacks", time.GetElapsedTime(began, told)));

            // A stop that comes while the host still starts is told at once, but the parts begin to stop only when the start has ended.
            since = Math.Max(began, told);
        }

        IHostedService? stopped = null;
        foreach (IHostedService service in services.Reverse())
        {
            if (service is not Mark mark)
            {
                stopped = service is IHoldsAService { Held: { } held } ? held : service;
                continue;
            }

            if (stopped is IStopsInParts several)
            {
                parts.AddRange(several.Stopped);
            }
            else if (stopped is not null && since is { } from && mark.Passed is { } passed)
            {
                parts.Add((NameOf(stopped.GetType()), time.GetElapsedTime(from, passed)));
            }

            since = mark.Passed;
            stopped = null;
        }

        string[] slow = [.. parts.Where(part => part.Took >= Worth).OrderByDescending(part => part.Took).Take(5)
            .Select(part => string.Create(CultureInfo.InvariantCulture, $"{part.Name} {part.Took.TotalSeconds:0.0} s"))];
        return slow.Length > 0 ? string.Join(", ", slow) : "no part took long";
    }

    private static string NameOf(Type type) => type.Name == WebServerService ? "web server" : type.Name;

    private static bool IsHosted(ServiceDescriptor service) => service.ServiceType == typeof(IHostedService) && !service.IsKeyedService;

    private static int FirstHosted(IServiceCollection services)
    {
        for (int at = 0; at < services.Count; at++)
        {
            if (IsHosted(services[at]))
            {
                return at;
            }
        }

        return -1;
    }

    private static ServiceDescriptor NewMark() =>
        ServiceDescriptor.Singleton<IHostedService>(services => new Mark(services.GetRequiredService<TimeProvider>()));

    private sealed class Mark(TimeProvider time) : IHostedService
    {
        public long? Passed { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Passed = time.GetTimestamp();
            return Task.CompletedTask;
        }
    }
}
