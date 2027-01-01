using System.Net.WebSockets;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace Bullseye.Control.Host.Modules.Added;

internal sealed class ModuleChannel(
    ModuleStates states, AddedModules modules, AddedModuleStore store, ModulePresence presence, TimeProvider time, IOptions<JsonOptions> json, ILoggerFactory loggers)
{
    public static readonly TimeSpan AliveEvery = TimeSpan.FromSeconds(30);

    public static readonly StreamPing Ping = new(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30));

    public const string PingKey = "module channel";

    public const int ReplacedCode = 4409;

    private readonly object[] _all = [states, modules, store, presence, time, json, loggers];

    public Task ServeAsync(WebSocket socket, ModuleWatch watch, CancellationToken aborted, CancellationToken stopping) => throw new NotImplementedException(_all.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
