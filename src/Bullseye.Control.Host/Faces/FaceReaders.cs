using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// Who may read and change the faces module's people, lists and faces: the one place that decides it, for its screen, its pictures, the
/// pushes and e-mails that name a person, and its calibration. The module's own user access feature (its manifest's
/// <c>userAccess</c>; permissions layer 1) at view reads the people and the lists, and with the recordings of a face's camera that face
/// and its picture; at manage it changes the lists and the people, gives verdicts and accepts a calibrated threshold. Admins have both;
/// any other user neither until given. Seeing every camera alone shows no one.
/// <para>
/// A person is shown to a viewer only through a gallery picture they may see (PR 463 review): a sample's picture follows the camera it was
/// seen on (kept with the sample, so retention taking its track changes nothing), and one of no known camera (an upload, a sample from
/// before) is shown only to a user who sees every camera. A person with no picture they may see is not shown to them at all.
/// </para>
/// </summary>
public sealed class FaceReaders : IListReaders
{
    private readonly ObjectStore? _objects;
    private readonly CameraStore? _cameras;
    private readonly IdentityStore? _identities;
    private readonly FaceSampleStore? _samples;
    private readonly FaceSightingStore? _sightings;

    /// <param name="module">The faces module, whose manifest declares its feature.</param>
    /// <param name="objects">The tracks, to find a sighting's camera; without them a sighting is never read.</param>
    /// <param name="cameras">The cameras, to tell who sees every one; without them only an admin does.</param>
    /// <param name="identities">The people, to tell a person of the module; without them nobody is shown by id (<see cref="Shows"/>).</param>
    /// <param name="samples">The people's pictures, whose cameras decide who is shown a person.</param>
    /// <param name="sightings">The faces that named someone, whose cameras show the person too.</param>
    public FaceReaders(ModuleManifest module, ObjectStore? objects = null, CameraStore? cameras = null, IdentityStore? identities = null,
        FaceSampleStore? samples = null, FaceSightingStore? sightings = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ModuleId = module.Id;
        Feature = FeatureOf(module);
        _objects = objects;
        _cameras = cameras;
        _identities = identities;
        _samples = samples;
        _sightings = sightings;
    }

    /// <summary>The faces module's one rule, built once at start (<see cref="ListReaders"/>).</summary>
    public static FaceReaders Of(IServiceProvider services, ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(module);
        return services.GetRequiredService<ListReaders>().Of(module.Id) as FaceReaders
            ?? throw new InvalidOperationException($"The faces module {module.Id} has no FaceReaders.");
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
    /// Whether <paramref name="who"/> may see a sample's picture: on the camera it was seen on (<see cref="MayRead(Principal?, string?)"/>),
    /// kept with the sample; one of no known camera (an upload, a sample from before) only with the feature and every camera.
    /// </summary>
    public bool MayReadSample(Principal? who, FaceSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return sample.CameraId is { } camera ? MayRead(who, camera) : MayRead(who) && SeesEveryCamera(who);
    }

    /// <summary>
    /// Whether <paramref name="who"/> is shown a person with these samples: one who sees every camera always (a person with no picture
    /// too); anyone else through a picture they may see (<see cref="MayReadSample"/>).
    /// </summary>
    public bool MayReadPerson(Principal? who, IEnumerable<FaceSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return MayRead(who) && (SeesEveryCamera(who) || samples.Any(sample => MayReadSample(who, sample)));
    }

    /// <summary>
    /// Whether <paramref name="who"/> is shown the person <paramref name="identityId"/> (Search's Person, a filter's person, Add to list's
    /// link): a person of the module, through a picture they may see (<see cref="MayReadPerson"/>), or named on a face of a camera they may
    /// read, as that face's claim is shown to them. Anything else, a made-up id, another module's identity, a person
    /// named only where they may not read, is not.
    /// </summary>
    public bool Shows(Principal? who, string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        if (!IsPerson(identityId) || !MayRead(who))
        {
            return false;
        }

        return (_samples is not null && MayReadPerson(who, _samples.Samples(identityId)))
            || (_sightings is not null && _sightings.NamingCameras(identityId).Any(camera => MayRead(who, camera)));
    }

    /// <summary>
    /// <see cref="Shows(Principal?, string)"/> for an identity already read (the audit's page reads its people in one query): the same rule,
    /// without reading the identity again, and without reading the person's pictures for one who sees every camera.
    /// </summary>
    public bool Shows(Principal? who, Identity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (identity.Kind != "person" || identity.Module != ModuleId || !MayRead(who))
        {
            return false;
        }

        return SeesEveryCamera(who)
            || (_samples is not null && _samples.Samples(identity.Id).Any(sample => MayReadSample(who, sample)))
            || (_sightings is not null && _sightings.NamingCameras(identity.Id).Any(camera => MayRead(who, camera)));
    }

    /// <summary>
    /// Whether <paramref name="who"/> may delete a person whose data is on <paramref name="cameras"/> (<see cref="IdentityDeletion.Cameras"/>,
    /// 1h Task 16): the feature at manage and the faces of every one of those cameras, since the delete takes the faces on all of them;
    /// a null camera (a sample of no known camera, such as an upload) needs every camera.
    /// </summary>
    public bool MayDeletePerson(Principal? who, IEnumerable<string?> cameras)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        return MayManage(who) && cameras.All(camera => camera is null ? MayRead(who) && SeesEveryCamera(who) : MayRead(who, camera));
    }

    /// <summary>
    /// Whether <paramref name="who"/> may enrol from an uploaded photo (1h Q6): a photo has no camera, so its sample is shown only to whoever
    /// sees every camera (<see cref="MayReadSample"/>); uploading it needs the feature at manage and every camera, the rule a delete has
    /// for a sample of no camera.
    /// </summary>
    public bool MayUpload(Principal? who) => MayDeletePerson(who, [null]);

    /// <summary>Whether <paramref name="identityId"/> is a person of the module now (a made-up id, another module's identity, or what a stopped delete left is not).</summary>
    public bool IsPerson(string identityId) => _identities?.Get(identityId) is { Kind: "person" } person && person.Module == ModuleId;

    /// <summary>
    /// The people <paramref name="who"/> is shown through a face (<see cref="Shows"/>'s second way): those named on a camera they may read,
    /// in one query, for a list of people. None without the feature.
    /// </summary>
    public IReadOnlySet<string> NamedOnReadable(Principal? who)
    {
        if (_sightings is null || !MayRead(who))
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        return _sightings.NamedOn([.. (_cameras?.List() ?? []).Select(camera => camera.Id).Where(camera => MayRead(who, camera))]);
    }

    /// <summary>Whether <paramref name="who"/> may watch the recordings of every camera there is: an admin always, anyone else of at least one.</summary>
    private bool SeesEveryCamera(Principal? who)
    {
        if (AccessControl.Decide(who, AccessAction.ChangeSystemSettings).Allowed)
        {
            return true;
        }

        IReadOnlyList<CameraRecord> cameras = _cameras?.List() ?? [];
        return cameras.Count > 0 && cameras.All(camera => AccessControl.Decide(who, AccessAction.ViewRecordings, camera.Id).Allowed);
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
