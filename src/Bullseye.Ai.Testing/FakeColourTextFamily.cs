using System.Globalization;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Testing;

/// <summary>
/// The text tower of the e2e image (1g Task 17): a sentence in the space of <see cref="FakeSmartSearchFamily"/>'s vectors, so that the
/// colours it names find the crops and scenes of those colours. Each colour word (<see cref="FakeSmartSearchFamily.Colours"/>) is that
/// colour less its own grey, which is what sets it apart from a grey picture: a picture of the colour scores well, a grey or black one
/// about nothing. The sentence's vector is the mean of its colours'. A sentence with no colour, or only black, white and grey, is the
/// image vectors' constant part alone. English words only, as the e2e asks.
/// </summary>
/// <param name="model">The name its vectors carry: the image tower's, so a sentence is compared with its pictures.</param>
/// <param name="version">The version its vectors carry: the image tower's.</param>
public sealed class FakeColourTextFamily(string model, string version) : ITextEmbedFamily
{
    private int _loads;

    public string ModuleId => SmartSearchModule.Id;

    public string Model { get; } = model ?? throw new ArgumentNullException(nameof(model));

    public string Version { get; } = version ?? throw new ArgumentNullException(nameof(version));

    public int Loads => Volatile.Read(ref _loads);

    public ITextEmbedModel Load(CancellationToken cancellation)
    {
        Interlocked.Increment(ref _loads);
        return new Loaded(this);
    }

    /// <summary>The sentence's vector, of the image vectors' length (not unit length: the pool scales it).</summary>
    public static float[] Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] words = text.ToLower(CultureInfo.InvariantCulture).Split([.. text.Where(c => !char.IsLetter(c)).Distinct()], StringSplitOptions.RemoveEmptyEntries);
        float r = 0, g = 0, b = 0;
        foreach ((string _, float cr, float cg, float cb) in FakeSmartSearchFamily.Colours.Where(colour => words.Contains(colour.Name, StringComparer.Ordinal)))
        {
            float grey = (cr + cg + cb) / 3;
            r += cr - grey;
            g += cg - grey;
            b += cb - grey;
        }

        return (r * r) + (g * g) + (b * b) < 1e-6f ? [0f, 0f, 0f, 1f] : [r, g, b, 0f];
    }

    private sealed class Loaded(FakeColourTextFamily family) : ITextEmbedModel
    {
        public string Model => family.Model;

        public string ModelVersion => family.Version;

        public string Device => "fake";

        public float[] Embed(string text, CancellationToken cancellation) => Of(text);

        public void Dispose()
        {
        }
    }
}
