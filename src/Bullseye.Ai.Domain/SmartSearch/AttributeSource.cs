namespace Bullseye.Ai.Domain.SmartSearch;

/// <summary>
/// Where an object's attributes come from (1g D6): zero-shot from its picture's vector (<see cref="ZeroShotAttributes"/>, the colours
/// since Task 1) or, later, a dedicated attribute model. Each answers, for a label, each of its attributes' values with a probability.
/// </summary>
public interface IAttributeSource
{
    /// <summary>
    /// The label's attributes on one crop: attribute, then value, then probability (each attribute's values sum to at most 1). None for
    /// a label it knows nothing of, or an empty label (a scene).
    /// </summary>
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Probabilities(ReadOnlySpan<float> vector, string label);
}
