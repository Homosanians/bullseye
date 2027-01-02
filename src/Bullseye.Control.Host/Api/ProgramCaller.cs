using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Control.Host.Tokens;

namespace Bullseye.Control.Host.Api;

/// <summary>The program a request came from: one with an access token, or an added module. One of the two is always there, and never both.</summary>
/// <param name="Id">The token's id or the module's source, <c>module:&lt;n&gt;</c>: what is counted for it is counted under this.</param>
/// <param name="Name">Its name as the audit log has it.</param>
public sealed record ProgramCaller(string Id, string Name, TokenRights Rights, AccessToken? Token, ModuleCaller? Module)
{
    /// <summary>The cameras it reaches, or null for all of them.</summary>
    public IReadOnlyList<string>? Cameras => Module is null ? Token!.Cameras : Module.Cameras;

    /// <summary>The names of its rights, as the API has them.</summary>
    public IReadOnlyList<string> RightNames => Module is null ? TokenRightRules.NamesOf(Rights) : ModuleRightRules.NamesOf(Rights);

    internal static ProgramCaller Of(AccessToken token) => new(token.Id, token.Name, token.Rights, token, null);

    internal static ProgramCaller Of(ModuleCaller module) => new(module.Source, module.Name, module.Rights, null, module);
}

/// <summary>Why a module that is not part of Bullseye is refused, in words it can act on, and the answer that says so.</summary>
public static class ModuleRefusals
{
    /// <summary>No person has allowed it yet, or one took that back.</summary>
    public const string NotAllowedYet = "not_allowed_yet";

    /// <summary>A person has switched it off.</summary>
    public const string Off = "module_off";

    /// <summary>Developer mode is off, and with it every module that is not part of Bullseye.</summary>
    public const string DeveloperModeOff = "developer_mode_off";

    /// <summary>It was not given the right this needs.</summary>
    public const string RightMissing = "right_missing";

    /// <summary>It sent an event of a kind its manifest does not describe.</summary>
    public const string UnknownKind = "unknown_kind";

    /// <summary>The event has ended, and is changed no more.</summary>
    public const string EventEnded = "event_ended";

    /// <summary>It asks or sends more than it may.</summary>
    public const string OverLimit = "over_limit";

    /// <summary>
    /// The refusal: 409 for an event that has ended, 429 for what is too much, else 403. With <paramref name="retryAfter"/> it says when to ask
    /// again.
    /// </summary>
    /// <param name="right">The right that is missing, by its name in the API, in a field of its own as a token is told.</param>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is none of this class's.</exception>
    public static IResult Of(string reason, string detail, TimeSpan? retryAfter = null, string? right = null)
    {
        int status = reason switch
        {
            EventEnded => StatusCodes.Status409Conflict,
            OverLimit => StatusCodes.Status429TooManyRequests,
            NotAllowedYet or Off or DeveloperModeOff or RightMissing or UnknownKind => StatusCodes.Status403Forbidden,
            _ => throw new ArgumentException("There is no such reason.", nameof(reason)),
        };
        var extensions = new Dictionary<string, object?> { ["reason"] = reason };
        if (right is not null)
        {
            extensions["right"] = right;
        }

        IResult problem = Problems.Of(status, Problems.ModuleRefused, "This module may not do this", detail, extensions: extensions);
        return retryAfter is { } wait ? new Later(problem, wait) : problem;
    }

    /// <summary>
    /// What keeps the module from doing anything as things are now, whatever its rights: one of the reasons, or null. What holds for every module
    /// comes first, then what it waits for.
    /// </summary>
    internal static string? StandingOf(ModuleCaller module, AddedModuleStore modules) => StandingOf(modules.DeveloperMode, module.Allowed, module.On);

    internal static string? StandingOf(bool developerMode, bool isAllowed, bool isOn) =>
        !developerMode ? DeveloperModeOff
        : !isAllowed ? NotAllowedYet
        : !isOn ? Off
        : null;

    /// <summary>The reasons of <see cref="StandingOf"/> in a sentence for who writes the module.</summary>
    internal static string DetailOf(string standing) => standing switch
    {
        DeveloperModeOff => "Developer mode is off, so no module that is not part of Bullseye may do anything.",
        NotAllowedYet => "An administrator has not allowed this module yet.",
        _ => "An administrator has switched this module off.",
    };

    private sealed class Later(IResult answer, TimeSpan wait) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return answer.ExecuteAsync(httpContext);
        }
    }
}
