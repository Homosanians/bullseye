using Microsoft.OpenApi;

namespace Bullseye.Control.Host.Integration;

/// <summary>A header that a route or a group of them puts on an answer, for the document. The generator cannot see it.</summary>
/// <param name="Status">The status of the answer.</param>
internal sealed record AnswerHeader(int Status, string Name, JsonSchemaType Type, string Description)
{
    public string? Format { get; init; }
}
