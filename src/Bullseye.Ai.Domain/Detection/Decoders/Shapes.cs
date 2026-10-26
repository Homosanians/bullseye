namespace Bullseye.Ai.Domain.Detection.Decoders;

/// <summary>The shape checks the decoders share.</summary>
internal static class Shapes
{
    public static OutputTensor Single(IReadOnlyList<OutputTensor> outputs, string family) => outputs.Count >= 1
        ? outputs[0]
        : throw new ArgumentException($"The {family} family takes one output; none came.", nameof(outputs));

    public static void Require(OutputTensor output, int rank, string family)
    {
        if (output.Rank != rank || output.Dimension(0) != 1)
        {
            throw new ArgumentException($"The {family} output '{output.Name}' must have rank {rank} and a batch of 1.", nameof(output));
        }

        long count = 1;
        foreach (int dimension in output.Shape.Span)
        {
            count *= dimension;
        }

        if (count != output.Values.Length)
        {
            throw new ArgumentException($"The {family} output '{output.Name}' holds {output.Values.Length} values, not the {count} its shape says.", nameof(output));
        }
    }

    public static void Require(IReadOnlyList<OutputTensor> outputs, int count, string family)
    {
        if (outputs.Count < count)
        {
            throw new ArgumentException($"The {family} family takes {count} outputs; {outputs.Count} came.", nameof(outputs));
        }
    }
}
