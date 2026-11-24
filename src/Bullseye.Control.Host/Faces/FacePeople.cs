using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// The deletes of the faces module's people (1h Task 7): one sample of a person, and a whole person (D11's first half). Each goes by
/// the ids the stores hold, never by a file path, and each is idempotent: a second call finds nothing and changes nothing.
/// <list type="bullet">
/// <item>A sample is removed only through its own person: the id of another person's sample deletes nothing.</item>
/// <item>A person: first every face of the sightings that named them, in <c>logs.sqlite</c> (their enrichments, vectors and crop files),
/// then the person in <c>control.sqlite</c> (their gallery, members, list rows, cooldowns and reviewed matches, then the gallery's
/// files). The person goes last, so a delete stopped between the two is finished by trying it again: the person is still there to be
/// found. Other people's samples are their own rows and files and stay, even one cut from a track that also named this person; the
/// objects and events of the sightings stay too (that a face was seen is recorded).</item>
/// </list>
/// Task 16 adds the rest of D11: the sightings found only by their event's suggestion, the events' data rewritten to "deleted identity",
/// the start and end audit rows and the resume after a restart (<c>faces_identity_deletions</c>).
/// </summary>
/// <param name="module">The faces module's id.</param>
public sealed class FacePeople(string module, IdentityStore identities, FaceSampleStore samples, FaceSightingStore sightings)
{
    /// <summary>Removes one sample of the person with its vector and crop file. False when this person has no such sample.</summary>
    public bool RemoveSample(string identityId, string sampleId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        ArgumentNullException.ThrowIfNull(sampleId);
        return IsPerson(identityId) && samples.Remove(identityId, sampleId);
    }

    /// <summary>
    /// Deletes a person of the module and the faces of every sighting that named them. A delete stopped after the person went (their
    /// sightings still naming the gone id) is finished too: those faces would otherwise stay named for ever, out of reach of unknown-face
    /// retention. False when there was nothing of such a person left, and always for another module's identity or another kind.
    /// </summary>
    public bool Delete(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        Identity? identity = identities.Get(identityId);
        if (identity is not null && !IsPerson(identity))
        {
            return false;
        }

        // Logs first, the person last: a delete stopped between the two finds the person again when tried again.
        int faces = sightings.DeleteObjects(sightings.NamingObjects(identityId));
        bool person = identity is not null && samples.DeleteIdentity(identityId);
        return person || faces > 0;
    }

    /// <summary>Whether anything of a person of this module is left: the person, or a sighting that still names their id.</summary>
    public bool HasData(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        return identities.Get(identityId) is { } identity ? IsPerson(identity) : sightings.NamingObjects(identityId).Count > 0;
    }

    /// <summary>Whether the id is a person of this module: never another module's identity, nor a kind other than <c>person</c>.</summary>
    public bool IsPerson(string identityId) => identities.Get(identityId) is { } identity && IsPerson(identity);

    private bool IsPerson(Identity identity) => identity.Module == module && identity.Kind == "person";
}
