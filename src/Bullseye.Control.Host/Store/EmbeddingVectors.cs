using System.Buffers.Binary;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// How a vector is stored (1h Task 3): little-endian float16, two bytes a dimension, in <c>embeddings.vector</c> and
/// <c>faces_samples.vector</c>. Half the size of float32, and the precision lost is far below what a face or image match tells apart.
/// </summary>
public static class EmbeddingVectors
{
    /// <exception cref="ArgumentException">The vector is empty, or holds a value that is not a finite number.</exception>
    public static byte[] Encode(IReadOnlyList<float> vector)
    {
        ArgumentNullException.ThrowIfNull(vector);
        if (vector.Count == 0)
        {
            throw new ArgumentException("A vector has at least one dimension.", nameof(vector));
        }

        var bytes = new byte[vector.Count * 2];
        for (int n = 0; n < vector.Count; n++)
        {
            if (!float.IsFinite(vector[n]))
            {
                throw new ArgumentException("A vector holds finite numbers only.", nameof(vector));
            }

            BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(n * 2), (Half)vector[n]);
        }

        return bytes;
    }

    /// <exception cref="ArgumentException">The bytes are not a whole number of float16 values.</exception>
    public static float[] Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0 || bytes.Length % 2 != 0)
        {
            throw new ArgumentException("A stored vector is a non-empty run of two-byte values.", nameof(bytes));
        }

        var vector = new float[bytes.Length / 2];
        for (int n = 0; n < vector.Length; n++)
        {
            vector[n] = (float)BinaryPrimitives.ReadHalfLittleEndian(bytes[(n * 2)..]);
        }

        return vector;
    }
}
