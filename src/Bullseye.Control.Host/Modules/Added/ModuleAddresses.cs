using System.Globalization;
using System.Net.WebSockets;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Integration;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>
/// The addresses for added modules alone, <c>api/integration/preview/module</c>: a module says here what it is, asks where it stands and hears when that changes. They may
/// still change, so they are not in <c>v1</c> and have a document of their own. All are open to a module that may do nothing yet or now, or its
/// program would never learn why. Nothing here makes a module or allows one.
/// </summary>
public static class ModuleAddresses
{
    /// <summary>The document these routes are described in.</summary>
    public const string DocumentName = "integration-preview";

    /// <summary>What a program is to do when its key is refused, in the same words wherever that is described.</summary>
    internal const string KeyRefused = "An administrator may make the key work again, so do not stop for good: try again slowly, every few minutes.";

    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        RouteGroupBuilder api = IntegrationApi.MapForPrograms(app, "api/integration/preview/module", DocumentName).WithTags("Module");
        api.MapPut("manifest", SendManifestAsync)
            .WithDescription("Says what the module is and what it asks for. Send it at every start: the same again changes nothing. One that differs is taken 10 times at once, then once a minute, and answered with 429 above that. A new right, name or author waits for an administrator, the rest acts at once.")
            .TakesJson<ModuleManifestModel>()
            .Produces<ModuleState>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ForModules(null, always: true);
        api.MapGet("state", (HttpContext context) => Stand(context))
            .WithDescription("Where the module stands: whether it may do anything now, what it was given and what is still asked.")
            .Produces<ModuleState>()
            .ForModules(null, always: true);
        api.MapGet("channel", OpenChannelAsync)
            .WithDescription("A WebSocket the module keeps open. It sends where the module stands, then the same whenever it changes, and every 30 seconds that it is alive. Each message is a `ModuleChannelMessage`. A module has one channel, and is connected while it is open. Keep reading, also while you work on a message: a program that does not read answers no ping, and its line is cut after 30 seconds. It closes with 4401 when the key is refused, and the reason is key_ended or removed. " + KeyRefused + " It closes with 4409, replaced, when the module opened another one: do not come straight back then, or two copies of the program take it from each other for ever. After any other close open it again.")
            .Produces(StatusCodes.Status101SwitchingProtocols)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ForModules(null, always: true);

        // The same socket over HTTP/2, where a WebSocket is an extended CONNECT. In no document: OpenAPI has no CONNECT.
        api.MapMethods("channel", ["CONNECT"], OpenChannelAsync)
            .ForModules(null, always: true)
            .ExcludeFromDescription();
    }

    private static async Task<IResult> SendManifestAsync(HttpContext context, AddedModules modules)
    {
        JsonBody.Read<byte[]> body = await JsonBody.ReadBytesAsync(context, PackageManifestReader.MaxBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        ModuleAnswer answer;
        try
        {
            answer = modules.Receive(context.Program()!.Module!.Number, body.Value);
        }
        catch (KeyNotFoundException)
        {
            return TokenGate.RefuseGone(context);
        }

        return answer switch
        {
            { Wait: { } wait } => ModuleRefusals.Of(
                ModuleRefusals.OverLimit,
                $"A module may change its manifest {ManifestAllowance.AtOnce.ToString(CultureInfo.InvariantCulture)} times at once, then once a minute. Nothing was changed. Wait as long as Retry-After says, then send it again.",
                wait),
            { Refusal: { } refusal } => Problems.Of(
                StatusCodes.Status409Conflict, Problems.Validation, "This is another module's manifest", refusal, errors: [AddedModules.MistakeOf(refusal)]),
            { Problems.Count: > 0 } => Problems.Of(
                StatusCodes.Status400BadRequest, Problems.Validation, "The manifest has mistakes", "Nothing was changed. Each mistake is in errors, by its field.", errors: answer.Problems),
            _ => Stand(context),
        };
    }

    private static IResult Stand(HttpContext context) =>
        context.RequestServices.GetRequiredService<ModuleStates>().Of(context.Program()!.Id) is { } state ? Results.Ok(state) : TokenGate.RefuseGone(context);

    private static async Task<IResult> OpenChannelAsync(HttpContext context, ModuleChannel channel, [FromKeyedServices(ModuleChannel.PingKey)] StreamPing ping, IHostApplicationLifetime lifetime)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            return Problems.Of(StatusCodes.Status400BadRequest, Problems.Validation, "This address is a WebSocket");
        }

        using ModuleWatch watch = context.WatchModule();
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync(ping.ToAcceptContext()).ConfigureAwait(false);
        await channel.ServeAsync(socket, watch, context.RequestAborted, lifetime.ApplicationStopping).ConfigureAwait(false);
        return Results.Empty;
    }
}
