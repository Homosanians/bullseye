using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The one-time code the first-run setup needs: without it, whoever reached a new box before its owner
/// could make the first admin. While the box has no account it holds a code, made at each start from the cryptographic random
/// generator, or the one <see cref="Variable"/> presets; the start prints a made code to the box's log once, and a preset one not
/// at all. Once the first admin exists the code is gone for good.
/// <para>
/// Kept in this process's memory only: never in the database, the settings, an audit row or an answer. Threads: any.
/// </para>
/// </summary>
public sealed class SetupCode
{
    /// <summary>The variable that, when set, is the code instead of a random one: for automation that sets up a fresh box.</summary>
    public const string Variable = "BULLSEYE_SETUP_CODE";

    /// <summary>Letters and digits that cannot be taken for one another when read off a screen: no 0, O, 1, I or L.</summary>
    public const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    /// <summary>The characters of a made code, in groups of <see cref="GroupLength"/>.</summary>
    public const int Length = 12;

    /// <summary>The characters between two dashes of a made code.</summary>
    public const int GroupLength = 4;

    private readonly Lock _gate = new();
    private byte[]? _hash;

    /// <summary>
    /// True when the last <see cref="Arm"/> took a preset shorter than a made code (<see cref="Length"/> characters once case,
    /// spaces and dashes are dropped): easier to guess than the code the box would make. The start warns of it; it still works.
    /// </summary>
    public bool PresetIsWeak { get; private set; }

    /// <summary>True while setup needs the code: armed, and no first admin made yet.</summary>
    public bool Required
    {
        get
        {
            lock (_gate)
            {
                return _hash is not null;
            }
        }
    }

    /// <summary>
    /// Makes the code for this start: <paramref name="preset"/> when it is set, otherwise a new random one.
    /// </summary>
    /// <returns>The code to print to the log, or null when it was preset (and must not be printed).</returns>
    public string? Arm(string? preset)
    {
        string? typed = Normalise(preset);
        string code = typed is { Length: > 0 } ? typed : RandomNumberGenerator.GetString(Alphabet, Length);
        PresetIsWeak = typed is { Length: > 0 } && typed.Length < Length;
        lock (_gate)
        {
            _hash = Hash(code);
        }

        return typed is { Length: > 0 } ? null : Shown(code);
    }

    /// <summary>The first admin exists: the code is gone, and no later answer can match it.</summary>
    public void Retire()
    {
        lock (_gate)
        {
            _hash = null;
        }
    }

    /// <summary>
    /// True when <paramref name="typed"/> is the code. Case, spaces and dashes do not matter. The comparison takes the same time
    /// wherever the first difference is. False when there is no code (the first admin exists, or nothing armed one).
    /// </summary>
    public bool Matches(string? typed)
    {
        string? normalised = Normalise(typed);
        if (string.IsNullOrEmpty(normalised))
        {
            return false;
        }

        byte[] candidate = Hash(normalised);
        lock (_gate)
        {
            return _hash is not null && CryptographicOperations.FixedTimeEquals(candidate, _hash);
        }
    }

    /// <summary>Upper case, with spaces and dashes dropped, so <c>abcd-efgh</c> and <c>ABCD EFGH</c> are one code. Null stays null.</summary>
    internal static string? Normalise(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var kept = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c != '-' && !char.IsWhiteSpace(c))
            {
                kept.Append(char.ToUpperInvariant(c));
            }
        }

        return kept.ToString();
    }

    /// <summary>The code in groups: <c>ABCD-EFGH-JKMN</c>.</summary>
    private static string Shown(string code) =>
        string.Join('-', Enumerable.Range(0, (code.Length + GroupLength - 1) / GroupLength)
            .Select(group => code.Substring(group * GroupLength, Math.Min(GroupLength, code.Length - (group * GroupLength)))));

    // Hashed, so the compare is of two values of one length and the code is not kept as text.
    private static byte[] Hash(string code) => SHA256.HashData(Encoding.UTF8.GetBytes(code));
}
