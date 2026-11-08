using System.Reflection;
using System.Text.RegularExpressions;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.Architecture;

/// <summary>
/// The AI side stays apart from the media core and the control host: it talks to them over the contracts only (the AI
/// host may run on another machine). One exception, by name: the AI host uses Media.Mp4's SPS parsers for the size of a recorded
/// main stream (1f Task 7), pure code with no I/O. Anything broader is a decision, not a reference.
/// </summary>
public partial class AiBoundaryTests
{
    private static readonly string[] AiProjects = ["Bullseye.Ai.Domain", "Bullseye.Ai.Decode", "Bullseye.Ai.Inference", "Bullseye.Ai.Host", "Bullseye.Ai.Testing"];

    /// <summary>The media and control projects an AI project may reference, by project, each with why.</summary>
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        // 1f Task 7: H264Sps and H265Sps, for the decoder's size from a recorded read's parameter sets.
        ["Bullseye.Ai.Host"] = ["Bullseye.Media.Mp4"],
    };

    private static readonly string[] OtherSides = ["Bullseye.Media.", "Bullseye.Control."];

    public static TheoryData<string> Projects() => [.. AiProjects];

    [Theory]
    [MemberData(nameof(Projects))]
    public void An_ai_project_references_no_media_or_control_project_but_the_ones_allowed_by_name(string project)
    {
        string text = File.ReadAllText(Path.Combine(SolutionFiles.Root, "src", project, project + ".csproj"));
        string[] referenced = [.. ProjectReference().Matches(text).Select(match => match.Groups[1].Value)];
        string[] allowed = Allowed.TryGetValue(project, out string[]? names) ? names : [];

        string[] wrong = [.. referenced.Where(name => OtherSides.Any(side => name.StartsWith(side, StringComparison.Ordinal)) && !allowed.Contains(name))];

        Assert.Empty(wrong);
    }

    [Theory]
    [MemberData(nameof(Projects))]
    public void An_ai_assembly_uses_no_media_or_control_assembly_but_the_ones_allowed_by_name(string project)
    {
        string[] allowed = Allowed.TryGetValue(project, out string[]? names) ? names : [];

        IEnumerable<string> used = Assembly.Load(project).GetReferencedAssemblies().Select(reference => reference.Name ?? string.Empty);

        string[] wrong = [.. used.Where(name => OtherSides.Any(side => name.StartsWith(side, StringComparison.Ordinal)) && !allowed.Contains(name))];

        Assert.Empty(wrong);
    }

    [GeneratedRegex(@"<ProjectReference\s+Include=""[^""]*?([A-Za-z0-9.]+)\.csproj""")]
    private static partial Regex ProjectReference();
}
