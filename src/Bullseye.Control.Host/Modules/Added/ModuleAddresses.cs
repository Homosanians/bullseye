using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>
/// The addresses for added modules alone, <c>api/integration/preview/module</c>: a module says here what it is and asks where it stands. They may
/// still change, so they are not in <c>v1</c> and have a document of their own. Both are open to a module that may do nothing yet or now, or its
/// program would never learn why. Nothing here makes a module or allows one.
/// </summary>
public static class ModuleAddresses
{
    /// <summary>The document these routes are described in.</summary>
    public const string DocumentName = "integration-preview";

    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        RouteGroupBuilder api = IntegrationApi.MapForPrograms(app, "api/integration/preview/module", DocumentName).WithTags("Module");
        api.MapPut("manifest", SendManifestAsync)
            .WithDescription("Says what the module is and what it asks for. Send it at every start: the same again changes nothing. A new right, name or author waits for an administrator, the rest acts at once.")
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
            { Refusal: { } refusal } => Problems.Of(
                StatusCodes.Status409Conflict, Problems.Validation, "This is another module's manifest", refusal, errors: [AddedModules.MistakeOf(refusal)]),
            { Problems.Count: > 0 } => Problems.Of(
                StatusCodes.Status400BadRequest, Problems.Validation, "The manifest has mistakes", "Nothing was changed. Each mistake is in errors, by its field.", errors: answer.Problems),
            _ => Stand(context),
        };
    }

    private static IResult Stand(HttpContext context)
    {
        IServiceProvider services = context.RequestServices;
        ProgramCaller program = context.Program()!;
        return services.GetRequiredService<AddedModules>().Look(program.Id) is { Module.Stage: ModuleStage.Live } look
            ? Results.Ok(StateOf(look, services.GetRequiredService<CameraStore>(), services.GetRequiredService<Func<ProgramLimits>>()()))
            : TokenGate.RefuseGone(context);
    }

    /// <summary>What a module is told of itself. It holds nothing of other modules, of people, or of a camera that it was not given.</summary>
    private static ModuleState StateOf(ModuleLook look, CameraStore cameras, ProgramLimits limits)
    {
        AddedModule module = look.Module;
        TokenRights rights = module.Allowed ? module.Rights : TokenRights.None;
        IReadOnlyList<string> waiting = ModuleRightRules.NamesOf((module.Asked?.Rights ?? TokenRights.None) & ~rights);
        bool isRefused = module.Allowed && module.RefusedRevision == module.Revision;
        return new ModuleState(
            ModuleStatuses.NameOf(ModuleStatuses.Of(module, look.DeveloperMode, look.Mistakes.Count > 0, isConnected: false)),
            ModuleRefusals.StandingOf(look.DeveloperMode, module.Allowed, module.On),
            ModuleRightRules.NamesOf(rights),
            isRefused ? [] : waiting,
            isRefused ? waiting : [],
            module.Allowed ? [.. cameras.List().Where(camera => module.Cameras?.Contains(camera.Id) != false).Select(camera => new ModuleCamera(camera.Id, camera.Name))] : [],
            new ModuleLimitsModel(limits.RequestsPerMinute),

            // No address takes an event of a module yet.
            [],
            [.. look.Mistakes.Select(mistake => new ModuleProblem(mistake.Path, mistake.Message))]);
    }
}
