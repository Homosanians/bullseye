namespace Bullseye.Control.Host.Faces;

/// <summary>
/// The one lock a track's face decision (<see cref="FaceIngest"/>) and the end of a person's delete (<see cref="IdentityDeletion"/>) share
/// (PR 486 review). A job reads the gallery when it starts and decides later; under this lock a decision checks that the person it names is
/// still a person, and the delete takes the person and then what still names them. So a decision either comes before the delete's last
/// pass, which takes its name, or after, and finds the person gone. One per box.
/// </summary>
public sealed class FaceDecisionGate
{
    public Lock Lock { get; } = new();
}
