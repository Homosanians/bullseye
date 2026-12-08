namespace Bullseye.Diagnostics.Redaction;

/// <summary>The install's token key: the same value gets the same token on one install and another on the next.</summary>
public sealed class TokenKey
{
    /// <summary>Takes the 32-byte key made once per install.</summary>
    public TokenKey(ReadOnlySpan<byte> key) => throw new NotImplementedException();

    /// <summary>The first 6 hex characters of the HMAC-SHA256 of <c>kind:value</c>, lower-cased.</summary>
    public string Hash6(SensitiveKind kind, string value) => throw new NotImplementedException();
}
