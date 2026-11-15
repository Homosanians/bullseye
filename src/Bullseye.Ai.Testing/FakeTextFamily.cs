using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Testing;

/// <summary>
/// A text model with no model (1g D11), for tests: each sentence gives a vector of 8 made from its characters, not unit length, so the
/// pool's scaling shows.
/// </summary>
public sealed class FakeTextFamily(string module = "smart_search", string model = "fake-text") : ITextEmbedFamily
{
    private int _loads;
    private int _unloads;

    public string ModuleId { get; } = module;

    public string Model { get; } = model;

    /// <summary>Thrown by every sentence while set: a model that fails.</summary>
    public Exception? Throws { get; set; }

    public int Loads => Volatile.Read(ref _loads);

    public int Unloads => Volatile.Read(ref _unloads);

    public ITextEmbedModel Load(CancellationToken cancellation)
    {
        Interlocked.Increment(ref _loads);
        return new Loaded(this);
    }

    private sealed class Loaded(FakeTextFamily family) : ITextEmbedModel
    {
        public string Model => family.Model;

        public string ModelVersion => "1";

        public string Device => "fake";

        public float[] Embed(string text, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (family.Throws is { } error)
            {
                throw error;
            }

            float[] vector = new float[8];
            for (int i = 0; i < text.Length; i++)
            {
                vector[i % vector.Length] += 1 + (text[i] % 7);
            }

            return vector;
        }

        public void Dispose() => Interlocked.Increment(ref family._unloads);
    }
}
