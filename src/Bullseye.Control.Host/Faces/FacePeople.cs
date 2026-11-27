using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// The faces module's people as the people API changes them (1h Task 7): removing one sample of a person, and telling a person of this
/// module from any other identity. A sample goes by the ids the store holds, never by a file path, and only through its own person: the
/// id of another person's sample deletes nothing; a second call finds nothing and changes nothing. A whole person is deleted by
/// <see cref="IdentityDeletion"/> (D11, Task 16).
/// </summary>
/// <param name="module">The faces module's id.</param>
public sealed class FacePeople(string module, IdentityStore identities, FaceSampleStore samples)
{
    /// <summary>Removes one sample of the person with its vector and crop file. False when this person has no such sample.</summary>
    public bool RemoveSample(string identityId, string sampleId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        ArgumentNullException.ThrowIfNull(sampleId);
        return IsPerson(identityId) && samples.Remove(identityId, sampleId);
    }

    /// <summary>Whether the id is a person of this module: never another module's identity, nor a kind other than <c>person</c>.</summary>
    public bool IsPerson(string identityId) => identities.Get(identityId) is { } identity && identity.Module == module && identity.Kind == "person";
}
