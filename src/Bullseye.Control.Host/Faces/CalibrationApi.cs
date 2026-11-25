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

/// <summary>An admin's review of a face match: <c>right</c> or <c>wrong</c>.</summary>
public sealed record FaceVerdictRequest(string? Verdict);

/// <summary>
/// The reviewed matches, the threshold proposed from them (null until there are enough, or when none clears the bar), the global
/// <c>faces.match_threshold</c> and whether an admin has accepted a calibrated one.
/// </summary>
public sealed record FaceCalibrationModel(int Reviewed, int Wrong, double? Proposed, double Current, bool Calibrated);

/// <summary>
/// The faces module's calibration (1h Task 9, D10), under its API prefix, for admins only:
/// <list type="bullet">
/// <item><c>sightings/{id}/verdict</c>: the admin marks the person a sighting named or suggested right or wrong, at the score it was named
/// or suggested with (the face event's <c>confidence</c>, or its suggestion's: the best crop's). Suggestions are reviewed too (owner,
/// 2026-11-25), so a proposal can go below today's threshold; a review never names anyone and never pushes. A sighting with neither has
/// nothing to review (422). A later review replaces an earlier one.</item>
/// <item><c>calibration</c>: the reviewed matches and the proposal (<see cref="Calibration"/>).</item>
/// <item><c>calibration/accept</c>: sets the global <c>faces.match_threshold</c> to the proposal, recomputed here, and makes the
/// threshold calibrated, so a name may be called high (<see cref="ConfidenceWords"/>). Audited with the user, the setting and both values
/// as whole percents, and saying that a camera's own threshold stays its own (global plus per-camera override; those
/// cameras show in Cameras that differ). 409 while nothing is proposed.</item>
/// </list>
/// Writes answer 409 while face recognition is off on every camera (<see cref="Modules.ModuleGate"/>). No person's name reaches the audit
/// row or a log line.
/// </summary>
public static class CalibrationApi
{
    private const int MaxBodyBytes = 1024;

    internal static void Map(RouteGroupBuilder group, ModuleManifest module, string name)
    {
        group.MapPost("sightings/{id}/verdict", (string id, HttpContext context, EventStore events, IdentityStore identities, FaceCalibrationStore calibration) =>
                VerdictAsync(context, module, events, identities, calibration, id))
            .WithName($"Review{name}Match").RequireAccess(AccessAction.ChangeSystemSettings).TakesJson<FaceVerdictRequest>()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("calibration", (FaceCalibrationStore calibration, SettingsStore settings) => Results.Ok(Model(calibration, settings)))
            .WithName($"Get{name}Calibration").RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<FaceCalibrationModel>();

        group.MapPost("calibration/accept", (HttpContext context, FaceCalibrationStore calibration, SettingsStore settings) =>
                Accept(context, calibration, settings))
            .WithName($"Accept{name}Calibration").RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<FaceCalibrationModel>()
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static FaceCalibrationModel Model(FaceCalibrationStore calibration, SettingsStore settings)
    {
        IReadOnlyList<ReviewedMatch> reviewed = calibration.Reviewed();
        return new FaceCalibrationModel(reviewed.Count, reviewed.Count(match => !match.Right), Calibration.Propose(reviewed),
            settings.ResolveGlobal().Settings.FaceMatchThreshold, calibration.IsCalibrated());
    }

    private static async Task<IResult> VerdictAsync(HttpContext context, ModuleManifest module, EventStore events, IdentityStore identities,
        FaceCalibrationStore calibration, string id)
    {
        JsonBody.Read<FaceVerdictRequest> body = await JsonBody.ReadAsync<FaceVerdictRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (id.Length == 0 || events.Find(EnrichmentIngest.EventIdOf(module.Id, id)) is not { } face)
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

    private static IResult Accept(HttpContext context, FaceCalibrationStore calibration, SettingsStore settings)
    {
        IReadOnlyList<ReviewedMatch> reviewed = calibration.Reviewed();
        if (Calibration.Propose(reviewed) is not { } proposed)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.CalibrationNotProposed, "No threshold is proposed yet",
                string.Create(CultureInfo.InvariantCulture,
                    $"Review at least {Calibration.MinReviewed} matches, {Calibration.MinWrong} of them wrong, so that a threshold keeps wrong matches under 1 in 100."));
        }

        double previous = settings.ResolveGlobal().Settings.FaceMatchThreshold;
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
