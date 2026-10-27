namespace Bullseye.Ai.Domain.Frames;

/// <summary>A grey picture: one byte per pixel, row by row. The pixels are a view over a pooled buffer that the producer owns.</summary>
public readonly record struct GreyPlane(int Width, int Height, ReadOnlyMemory<byte> Pixels);
