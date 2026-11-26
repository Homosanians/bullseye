using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Localization;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Bullseye.Control.Host.Faces;

/// <summary>A faces manager's review of a face match: <c>right</c> or <c>wrong</c>.</summary>
public sealed record FaceVerdictRequest(string? Verdict);

/// <summary>
/// The reviews, the threshold proposed from them (null until there are enough, or when no rule proposes one), the global
/// <see cref="SettingPaths.FaceMatchThreshold"/>, whether a calibrated one was accepted, the rule of the proposal (<c>lower</c>, <c>raise</c>,
/// null for none), when nothing lowers it, how many more confirmed matches with none wrong would (null when not said), and when the latest
/// calibrated threshold was accepted and its value (null while none was; 1h Task 14 shows "Calibrated on" while the threshold in force is
/// that value, else "Set by hand").
/// </summary>
public sealed record FaceCalibrationModel(int Reviewed, int Wrong, double? Proposed, double Current, bool Calibrated, string? Rule, int? LowerNeeds,
    DateTimeOffset? CalibratedAt, double? CalibratedThreshold);

/// <summary>An accept of the proposal: <c>threshold</c> is the value the caller was shown, refused (409) when the proposal is another now.</summary>
public sealed record FaceCalibrationAcceptRequest(double? Threshold);

/// <summary>
/// The faces module's calibration (1h Task 9, D10), under its API prefix, for users with the faces feature at manage (admins have it;
/// <see cref="FaceReaders"/>), and a verdict only on a face of a camera whose recordings they may see:
/// <list type="bullet">
/// <item><c>sightings/{id}/verdict</c>: a manager marks the person a sighting named or suggested right or wrong, at the score it was named
/// or suggested with (the face event's <c>confidence</c>, or its suggestion's: the best crop's). Suggestions are reviewed too (owner,
/// 2026-11-25), so a proposal can go below today's threshold; a review never names anyone and never pushes. A sighting with neither has
/// nothing to review (422). A later review replaces an earlier one.</item>
/// <item><c>calibration</c>: the reviewed matches and the proposal (<see cref="Calibration"/>).</item>
/// <item><c>calibration/accept</c>: sets the global <see cref="SettingPaths.FaceMatchThreshold"/> to the proposal, recomputed here, and makes the
/// threshold calibrated, so a name may be called high (<see cref="ConfidenceWords"/>). Audited with the user, the setting and both values
/// as whole percents, and saying that a camera's own threshold stays its own (global plus per-camera override; those
/// cameras show in Cameras that differ). 409 while nothing is proposed.</item>
/// </list>
/// Writes (a review, an accept) answer 409 <c>module-off</c> while face recognition is off on every camera: the module gate refuses every
/// write under the module's API prefix (<see cref="Modules.ModuleGate"/>); the calibration still reads. No person's name reaches the audit
/// row or a log line.
/// </summary>
public static class CalibrationApi
{
    private const int MaxBodyBytes = 1024;

    internal static void Map(RouteGroupBuilder group, ModuleManifest module, string name)
    {
        group.MapPost("sightings/{id}/verdict", (string id, HttpContext context, EventStore events, IdentityStore identities, FaceCalibrationStore calibration) =>
                VerdictAsync(context, module, events, identities, calibration, id))
            .WithName($"Review{name}Match").ManagesFaces(module).TakesJson<FaceVerdictRequest>()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("calibration", (FaceCalibrationStore calibration, SettingsStore settings) => Results.Ok(Model(calibration, settings)))
            .WithName($"Get{name}Calibration").ManagesFaces(module)
            .Produces<FaceCalibrationModel>();

        group.MapPost("calibration/accept", (HttpContext context, FaceCalibrationStore calibration, SettingsStore settings) =>
                AcceptAsync(context, calibration, settings))
            .WithName($"Accept{name}Calibration").ManagesFaces(module).TakesOptionalJson<FaceCalibrationAcceptRequest>()
            .Produces<FaceCalibrationModel>()
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static FaceCalibrationModel Model(FaceCalibrationStore calibration, SettingsStore settings)
    {
        IReadOnlyList<ReviewedMatch> reviewed = calibration.Reviewed();
        double current = settings.ResolveGlobal().Settings.FaceMatchThreshold;
        CalibrationProposal proposal = Calibration.Propose(reviewed, current);
        string? rule = proposal.Rule switch
        {
            CalibrationRule.Lower => "lower",
            CalibrationRule.Raise => "raise",
            _ => null,
        };
        return new FaceCalibrationModel(reviewed.Count, reviewed.Count(match => !match.Right), proposal.Threshold, current,
            calibration.IsCalibrated(), rule, proposal.LowerNeeds, calibration.CalibratedAt(), calibration.CalibratedThreshold());
    }

    private static async Task<IResult> VerdictAsync(HttpContext context, ModuleManifest module, EventStore events, IdentityStore identities,
        FaceCalibrationStore calibration, string id)
    {
        JsonBody.Read<FaceVerdictRequest> body = await JsonBody.ReadAsync<FaceVerdictRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (id.Length == 0 || events.Find(EnrichmentIngest.EventIdOf(module.Id, id)) is not { } face
            || !FaceReaders.Of(context.RequestServices, module).MayRead(context.Principal(), face.CameraId))
        {
            return Problems.Missing("The sighting");
        }

        if (Claim(face.Data) is not (string identity, double score))
        {
            return Problems.Invalid(new FieldError("verdict", "Only a face that names or suggests someone is reviewed."));
        }

        // A person deleted (or being deleted, D11) keeps no review: their reviews went with them.
        if (identities.Get(identity) is null)
        {
            return Problems.Invalid(new FieldError("verdict", "The person this face named was deleted."));
        }

        if (body.Value!.Verdict is not (FaceCalibrationStore.Right or FaceCalibrationStore.Wrong))
        {
            return Problems.Invalid(new FieldError("verdict", "Right or wrong."));
        }

        calibration.SetVerdict(id, identity, context.SignedInUser()?.Id ?? "-", body.Value.Verdict, score);
        return Results.NoContent();
    }

    /// <summary>The person a face event names, or else suggests, with its score; null for an unknown face.</summary>
    private static (string Identity, double Score)? Claim(IReadOnlyDictionary<string, string> data)
    {
        if (data.GetValueOrDefault(FaceIngest.IdentityData) is { Length: > 0 } named
            && double.TryParse(data.GetValueOrDefault(EnrichmentIngest.ConfidenceData), NumberStyles.Float, CultureInfo.InvariantCulture, out double score))
        {
            return (named, score);
        }

        if (data.GetValueOrDefault(FaceIngest.SuggestionData) is not { Length: > 0 } suggestion)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(suggestion);
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("identityId", out JsonElement id) && id.GetString() is { Length: > 0 } suggested
                && root.TryGetProperty("confidence", out JsonElement confidence) && confidence.TryGetDouble(out double near)
                    ? (suggested, near)
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<IResult> AcceptAsync(HttpContext context, FaceCalibrationStore calibration, SettingsStore settings)
    {
        double? expected = null;
        if (JsonBody.HasBody(context.Request))
        {
            JsonBody.Read<FaceCalibrationAcceptRequest> body = await JsonBody.ReadAsync<FaceCalibrationAcceptRequest>(context, MaxBodyBytes).ConfigureAwait(false);
            if (body.Problem is not null)
            {
                return body.Problem;
            }

            expected = body.Value?.Threshold;
        }

        IReadOnlyList<ReviewedMatch> reviewed = calibration.Reviewed();
        double previous = settings.ResolveGlobal().Settings.FaceMatchThreshold;
        // Recomputed from today's threshold on every accept, so accepting again never walks it down without the bound.
        if (Calibration.Propose(reviewed, previous).Threshold is not { } proposed)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.CalibrationNotProposed, "No threshold is proposed yet",
                string.Create(CultureInfo.InvariantCulture,
                    $"Review at least {Calibration.MinReviewed} matches, {Calibration.MinWrong} of them wrong. A raise needs wrong matches above today's threshold; a lowering needs enough confirmed matches above the lower one."));
        }

        // The value the caller was shown, when it says one: a proposal that moved meanwhile is not written under another's name.
        if (expected is { } shown && Math.Abs(shown - proposed) > 1e-9)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.CalibrationChanged, "The proposed threshold changed",
                string.Create(CultureInfo.InvariantCulture,
                    $"Bullseye now proposes {WholePercent.Of(proposed)}, not {WholePercent.Of(shown)}. Nothing was changed; read the calibration again."));
        }

        int wrong = reviewed.Count(match => !match.Right);
        SettingsSaveResult saved = settings.UpdateGlobal(new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            [SettingPaths.FaceMatchThreshold] = JsonSerializer.SerializeToElement(proposed),
        });
        if (!saved.IsSaved)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.SettingsChanged, "The settings changed meanwhile", "Accept the proposal again.");
        }

        string user = context.SignedInUser()?.Name ?? "-";
        calibration.Accept(proposed, previous, reviewed.Count, wrong, context.SignedInUser()?.Id ?? "-");
        context.Record(AuditActions.SettingsChanged, string.Create(CultureInfo.InvariantCulture,
            $"{user} accepted the calibrated face match threshold, {SettingPaths.FaceMatchThreshold}, from {WholePercent.Of(previous)} to {WholePercent.Of(proposed)}, from {reviewed.Count} reviewed matches, {wrong} of them wrong. Cameras with their own threshold keep it."));
        return Results.Ok(Model(calibration, settings));
    }
}
