namespace Bullseye.Control.Host.Api;

/// <summary>An optional request header a route reads itself, so that the API document lists it (the PTZ client header of round 2).</summary>
public sealed record OptionalHeaderMetadata(string Name, string Description);
