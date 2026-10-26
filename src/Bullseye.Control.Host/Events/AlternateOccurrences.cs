using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// The occurrences of one camera's groups of alternates (<see cref="Bullseye.Control.Domain.Events.TopicRule.Alternates"/>): topics a
/// camera sends side by side for one thing, such as a rule-engine motion and a video-source motion alarm. A group is one event while
/// any of its members (a topic and what it is about) says on; it starts with the first member on, whichever topic that is, and ends
/// with the last member off. A member that goes quiet does not hold the others back, and none is preferred. Not thread safe: one per
/// camera loop, which handles one notification at a time.
/// </summary>
internal sealed class AlternateOccurrences
{
    private readonly Dictionary<string, HashSet<string>> _on = new(StringComparer.Ordinal);
    private readonly HashSet<string> _confirmed = new(StringComparer.Ordinal);

    /// <summary>The key of a group's event: the same for every member and after a restart, and nothing a camera wrote.</summary>
    public static string KeyOf(string group) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("alternates|" + group.ToLowerInvariant())))[..16];

    /// <summary>True when the group's event is open.</summary>
    public bool IsOpen(string group) => _on.ContainsKey(group);

    /// <summary>A member says on. True when it is the first, so the group's event is to be started.</summary>
    public bool On(string group, string member)
    {
        _confirmed.Add(member);
        if (!_on.TryGetValue(group, out HashSet<string>? members))
        {
            _on[group] = [member];
            return true;
        }

        members.Add(member);
        return false;
    }

    /// <summary>A member says off, or is deleted. True when it was the last one on, so the group's event is to be ended.</summary>
    public bool Off(string group, string member)
    {
        _confirmed.Remove(member);
        if (!_on.TryGetValue(group, out HashSet<string>? members) || !members.Remove(member) || members.Count > 0)
        {
            return false;
        }

        _on.Remove(group);
        return true;
    }

    /// <summary>
    /// The event of this key was ended by someone else (it was not confirmed after a new subscription): if it is a group's, the group's
    /// members are forgotten, so that the next member on starts a new one.
    /// </summary>
    public void ForgetKey(string eventKey)
    {
        foreach (string group in _on.Keys.Where(group => KeyOf(group) == eventKey).ToList())
        {
            _on.Remove(group);
        }
    }

    /// <summary>A new subscription starts: what it confirms (a member says on again) is kept at <see cref="DropUnconfirmed"/>.</summary>
    public void NewSubscription() => _confirmed.Clear();

    /// <summary>
    /// Forgets the members the new subscription did not confirm, so that a member that went off while the box could not hear it does not
    /// hold its group's event open. Returns the groups left with no member: their events are not confirmed and are ended with the others.
    /// </summary>
    public List<string> DropUnconfirmed()
    {
        List<string> emptied = [];
        foreach ((string group, HashSet<string> members) in _on)
        {
            members.RemoveWhere(member => !_confirmed.Contains(member));
            if (members.Count == 0)
            {
                emptied.Add(group);
            }
        }

        foreach (string group in emptied)
        {
            _on.Remove(group);
        }

        return emptied;
    }
}
