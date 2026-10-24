using System.Text.Json;
using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// A camera scope as the control database keeps it: <c>{"kind":"allExcept","cameras":["a","b"]}</c>, the
/// cameras sorted, so one scope has one text. Reading is never trusting: a text that does not parse, names
/// another kind, or holds an id that is not a canonical camera id reads as no cameras at all (fail closed).
/// </summary>
public static class CameraScopeJson
{
    private const string AllExcept = "allExcept";
    private const string NoneExcept = "noneExcept";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static string Write(CameraScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return JsonSerializer.Serialize(
            new Stored
            {
                Kind = scope.Kind == ScopeKind.AllExcept ? AllExcept : NoneExcept,
                Cameras = [.. scope.Cameras.Order(StringComparer.Ordinal)],
            },
            Options);
    }

    /// <summary>The scope of a stored text; <see cref="CameraScope.None"/> when the text is damaged.</summary>
    public static CameraScope Read(string? text) => TryRead(text, out CameraScope scope) ? scope : CameraScope.None;

    /// <summary>True when the text is a scope this release wrote or could have written; otherwise <paramref name="scope"/> is no cameras.</summary>
    public static bool TryRead(string? text, out CameraScope scope)
    {
        scope = CameraScope.None;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            Stored? stored = JsonSerializer.Deserialize<Stored>(text, Options);
            if (stored?.Cameras is null)
            {
                return false;
            }

            switch (stored.Kind)
            {
                case AllExcept:
                    scope = CameraScope.AllExcept(stored.Cameras);
                    return true;
                case NoneExcept:
                    scope = CameraScope.NoneExcept(stored.Cameras);
                    return true;
                default:
                    return false;
            }
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            scope = CameraScope.None;
            return false;
        }
    }

    private sealed class Stored
    {
        public string? Kind { get; init; }

        public string[]? Cameras { get; init; }
    }
}
