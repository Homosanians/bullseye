using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Builder;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// Who may read and change the faces module's people, lists and faces: the one place that decides it, for its screen, its pictures, the
/// pushes and e-mails that name a person, and its calibration. The module's own user access feature (its manifest's
/// <c>userAccess</c>; permissions layer 1) at view reads the people and the lists, and with the recordings of a face's camera that face
/// and its picture; at manage it changes the lists and the people, gives verdicts and accepts a calibrated threshold. Admins have both;
/// any other user neither until given. Seeing every camera alone shows no one.
/// </summary>
public sealed class FaceReaders : IListReaders
{
    private readonly ObjectStore? _objects;

    /// <param name="module">The faces module, whose manifest declares its feature.</param>
    /// <param name="objects">The tracks, to find a sighting's camera; without them a sighting is never read.</param>
    public FaceReaders(ModuleManifest module, ObjectStore? objects = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ModuleId = module.Id;
        Feature = FeatureOf(module);
        _objects = objects;
    }

    public string ModuleId { get; }

    /// <summary>The module's feature for users.</summary>
    public UserFeature Feature { get; }

    /// <summary>
    /// The feature of a faces module: its manifest's <c>userAccess</c>. A faces module that declares none is refused at start, so its
    /// people are never read by a rule nobody chose.
    /// </summary>
    public static UserFeature FeatureOf(ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return module.UserAccess?.ToFeature()
            ?? throw new InvalidOperationException($"The faces module {module.Id} declares no userAccess: its people would have no access rule.");
    }

    /// <summary>Whether <paramref name="who"/> may read the module's people and lists: the feature at view.</summary>
    public bool MayRead(Principal? who) => AccessControl.DecideFeature(who, Feature, FeatureLevel.View).Allowed;

    /// <summary>
    /// Whether <paramref name="who"/> may read a face seen on <paramref name="cameraId"/>, and the person it names: the feature at view and
    /// that camera's recordings. A face of no camera is read with the feature alone.
    /// </summary>
    public bool MayRead(Principal? who, string? cameraId) =>
        MayRead(who) && (cameraId is null || AccessControl.Decide(who, AccessAction.ViewRecordings, cameraId).Allowed);

    /// <summary>Whether <paramref name="who"/> may change the lists and the people, give verdicts and accept calibration: the feature at manage.</summary>
    public bool MayManage(Principal? who) => AccessControl.DecideFeature(who, Feature, FeatureLevel.Manage).Allowed;

    /// <summary>
    /// Whether <paramref name="who"/> may read the face of a sighting (a person track, by its object id): on a camera they may read faces
    /// of. A track that is not there is not read.
    /// </summary>
    public bool MayReadSighting(Principal? who, string sightingId)
    {
        ArgumentNullException.ThrowIfNull(sightingId);
        return _objects?.Find(sightingId) is { } track && MayRead(who, track.CameraId);
    }

    /// <summary>
    /// Whether <paramref name="who"/> may see a sample's picture: a sample cut from a sighting whose track is still there, on its camera
    /// (<see cref="MayRead(Principal?, string?)"/>); an uploaded photo, or a sample whose track is gone, with the feature alone.
    /// </summary>
    public bool MayReadSample(Principal? who, FaceSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return sample.SourceObjectId is { } from && _objects?.Find(from) is { } track ? MayRead(who, track.CameraId) : MayRead(who);
    }
}

/// <summary>
/// The gates every faces route goes through (<see cref="FaceReaders"/>): a read needs the feature at view, a change at manage, each on top
/// of a signed-in user. They state the feature on the route (<see cref="Access.FeatureMetadata"/>), so the module gate, the route matrix
/// and the faces route guard read it.
/// </summary>
public static class FaceRoutes
{
    /// <summary>A read of the module's people, lists or faces.</summary>
    public static RouteHandlerBuilder ReadsFaces(this RouteHandlerBuilder route, ModuleManifest module) =>
        route.RequireAccess(AccessAction.UseApp).RequireFeature(FaceReaders.FeatureOf(module), FeatureLevel.View);

    /// <summary>A change to the module's lists or people, a verdict, or the calibration.</summary>
    public static RouteHandlerBuilder ManagesFaces(this RouteHandlerBuilder route, ModuleManifest module) =>
        route.RequireAccess(AccessAction.UseApp).RequireFeature(FaceReaders.FeatureOf(module), FeatureLevel.Manage);
}
