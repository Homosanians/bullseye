using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// Who may read the faces module's people, lists and faces (1h Task 7; PR 458 review: the same rule for its screen, its pictures and the
/// pushes that name a person, until the owner decides a faces access level): an admin, or a user who may see the recordings of every
/// camera, of at least one (a gallery is every camera's). With no camera nobody but an admin does: every camera of none would let any
/// signed-in user see the faces.
/// </summary>
public sealed class FaceReaders(string module, CameraStore cameras) : IListReaders
{
    private readonly CameraStore _cameras = cameras ?? throw new ArgumentNullException(nameof(cameras));

    public string ModuleId { get; } = module ?? throw new ArgumentNullException(nameof(module));

    public bool MayRead(Principal? who) => MayRead(who, _cameras.List());

    /// <summary>The rule itself, over the cameras there are now.</summary>
    public static bool MayRead(Principal? who, IReadOnlyList<CameraRecord> cameras)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        return who is not null
            && (AccessControl.Decide(who, AccessAction.ChangeSystemSettings).Allowed
                || (cameras.Count > 0 && cameras.All(camera => AccessControl.Decide(who, AccessAction.ViewRecordings, camera.Id).Allowed)));
    }
}
