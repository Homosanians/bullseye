using System.Diagnostics;
using System.Text;
using Bullseye.Control.Host.Api;
using Microsoft.AspNetCore.Diagnostics;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// What an exception no route caught comes to: a 500 problem of type <see cref="Problems.Internal"/>
/// that says nothing about it, and one log line with the exception types, the route pattern (not
/// the path), the trace id and the stack. The messages are left out, the inner ones too: an
/// exception from an HTTP client, gRPC or a camera can quote a host, a port or what was sent, and
/// nothing here can tell which do. The type and the stack are what a developer needs to find it.
/// Because this handler answers, the exception handler middleware writes no line of its own.
/// A <see cref="BadHttpRequestException"/> is the client's doing, not a failure, and is answered
/// with its own status instead (<see cref="RefuseAsync"/>). A <see cref="Store.LogDatabaseRefusedException"/> is not a failure of
/// the request either: the logs database was refused at the start, and the answer is a 503 of type <see cref="Problems.LogsOff"/>.
/// </summary>
internal sealed class RequestFailureHandler(ILoggerFactory loggers) : IExceptionHandler
{
    private const int MaxDepth = 8;

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.ApiCategory);

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);
        // The middleware clears the endpoint before it calls a handler; the feature keeps it.
        Endpoint? endpoint = httpContext.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? httpContext.GetEndpoint();
        string route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)";
        if (exception is BadHttpRequestException refused)
        {
            return await RefuseAsync(httpContext, route, refused).ConfigureAwait(false);
        }

        // Not a failure of this request: the logs database was refused at the start, which its own Error line and health already say.
        if (exception is Store.LogDatabaseRefusedException && !httpContext.Response.HasStarted)
        {
            // The reason as health says it, without the file's path; the web app puts it in the (i) of "Event log unavailable". It tells of the
            // disk and the version of the server, which no right of a program covers, so a program is told only where a person can read it.
            string? reason = httpContext.Program() is null ? httpContext.RequestServices.GetService<Store.LogDatabase>()?.Problem : null;
            httpContext.Response.Clear();
            await Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.LogsOff, "The event log is unavailable", Sentence(reason))
                .ExecuteAsync(httpContext)
                .ConfigureAwait(false);
            return true;
        }

        string trace = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;
        (string types, string stack) = Describe(exception);
        ControlLog.RequestFailed(_logger, route, types, trace, stack);

        if (httpContext.Response.HasStarted)
        {
            return true;
        }

        httpContext.Response.Clear();
        await Problems.Of(StatusCodes.Status500InternalServerError, Problems.Internal, "Something failed on the server", $"Trace {trace}.")
            .ExecuteAsync(httpContext)
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The server refused what the client sent (a malformed or over-long body, one that came too
    /// slowly): the client's fault, not ours. Its own status (400, 408 or 413; anything else
    /// becomes 400) as a <see cref="Problems.Validation"/> problem, and one Information line with
    /// the status and the route, without the message or a stack.
    /// </summary>
    private async Task<bool> RefuseAsync(HttpContext context, string route, BadHttpRequestException refused)
    {
        (int status, string reason, string title) = refused.StatusCode switch
        {
            StatusCodes.Status408RequestTimeout => (StatusCodes.Status408RequestTimeout, "body_too_slow", "The request body came too slowly"),
            StatusCodes.Status413PayloadTooLarge => (StatusCodes.Status413PayloadTooLarge, "body_too_large", "The request body is too large"),
            _ => (StatusCodes.Status400BadRequest, "request_malformed", "The request could not be read"),
        };
        System.Net.IPAddress? source = ClientAddress.Of(context);
        if (!context.LogRefusedBody(_logger, route, reason))
        {
            ControlLog.BadRequest(_logger, route, source, status, reason);
        }

        if (context.Response.HasStarted)
        {
            return true;
        }

        context.Response.Clear();
        await Problems.Of(status, Problems.Validation, title).ExecuteAsync(context).ConfigureAwait(false);
        return true;
    }

    /// <summary>The refusal's reason as a sentence of its own ("It has schema version 31 …."), or where to read it when there is none.</summary>
    private static string Sentence(string? reason) =>
        string.IsNullOrEmpty(reason)
            ? "System, Health says why."
            : string.Concat(reason[..1].ToUpperInvariant(), reason.AsSpan(1), ".");

    /// <summary>The type of every exception in the chain, outer first, and each one's stack without its message.</summary>
    internal static (string Types, string Stack) Describe(Exception exception)
    {
        var types = new List<string>();
        var stack = new StringBuilder();
        var pending = new Queue<Exception>([exception]);
        while (pending.Count > 0 && types.Count < MaxDepth)
        {
            Exception current = pending.Dequeue();
            string name = current.GetType().FullName ?? current.GetType().Name;
            types.Add(name);
            stack.Append(name).Append(':').Append('\n').Append(current.StackTrace ?? "   (no stack)").Append('\n');
            if (current is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.InnerExceptions)
                {
                    pending.Enqueue(inner);
                }
            }
            else if (current.InnerException is { } inner)
            {
                pending.Enqueue(inner);
            }
        }

        return (string.Join(" <- ", types), stack.ToString());
    }
}
