using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Control.Host.Tokens;

namespace Bullseye.Control.Host.Api;

public sealed record ProgramCaller(string Id, string Name, TokenRights Rights, AccessToken? Token, AddedModule? Module);

public static class ProgramCallers
{
    public static ProgramCaller? Program(this HttpContext context) => null;
}

public static class ModuleRefusals
{
    public static IResult Of(string reason, string detail, TimeSpan? retryAfter = null) => Results.Empty;
}
