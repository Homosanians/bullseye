namespace Bullseye.Control.Host.Api;

// The shapes of api/v1, as web/src/api/types.ts has them. Property names are camelCase on the wire.

/// <summary><paramref name="State"/> is <c>setup</c>, <c>signedOut</c> or <c>signedIn</c>; <paramref name="UserName"/> is null unless signed in.</summary>
public sealed record SessionModel(string State, string? UserName)
{
    public static SessionModel Setup { get; } = new("setup", null);

    public static SessionModel SignedOut { get; } = new("signedOut", null);

    public static SessionModel SignedIn(string userName) => new("signedIn", userName);
}

/// <summary>The body of <c>POST session</c> and <c>POST setup</c>. Either member may be missing from the JSON, which reads as null.</summary>
public sealed record CredentialsModel(string? Username, string? Password)
{
    /// <summary>Without the password, nor the name: a record prints every member, and people type passwords into the name field.</summary>
    public override string ToString() => nameof(CredentialsModel);
}

/// <summary>One refused field of a 422 <c>validation</c> problem. <paramref name="Message"/> is plain text and never repeats the value.</summary>
public sealed record FieldError(string Path, string Message);

public sealed record ListModel<T>(IReadOnlyList<T> Items);
