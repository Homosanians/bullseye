using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Host.Tokens;

/// <summary>What a token's rights let it do, as the audit log and the server's log say it to a person. A program is told the wire name.</summary>
internal static class RightWords
{
    /// <summary>Each right, in the order they are listed.</summary>
    public static readonly (TokenRights Right, string Words)[] All =
    [
        (TokenRights.Read, "read events"),
        (TokenRights.Images, "see pictures and recordings"),
        (TokenRights.Names, "be told names"),
        (TokenRights.SeeMode, "see the mode"),
        (TokenRights.SwitchMode, "switch the mode"),
    ];

    /// <exception cref="ArgumentException">Not a single right.</exception>
    public static string Of(TokenRights one) =>
        Array.Find(All, each => each.Right == one).Words ?? throw new ArgumentException("Not a single right.", nameof(one));
}
