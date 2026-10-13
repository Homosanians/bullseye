using System.Reflection;
using System.Text.RegularExpressions;

namespace Bullseye.Tests.Unit.Contracts;

/// <summary>One project of <c>Bullseye.slnx</c>: its path as the solution spells it, and the name of the assembly it builds.</summary>
internal sealed record SolutionProject(string Path, string AssemblyName)
{
    /// <summary>Where the project's assembly lies when the unit tests reference the project.</summary>
    public string BesideTheTests => System.IO.Path.Combine(AppContext.BaseDirectory, AssemblyName + ".dll");
}

/// <summary>The repository as the tests find it: by walking up from where they run to the solution file.</summary>
internal static partial class SolutionFiles
{
    public const string SolutionName = "Bullseye.slnx";

    /// <summary>The directory that holds the solution file.</summary>
    public static string Root { get; } = FindRoot();

    public static string File(params string[] parts) => Path.Combine([Root, .. parts]);

    /// <summary>Every project the solution lists under <c>src/</c> and <c>tools/</c>, in the solution's order.</summary>
    public static IReadOnlyList<SolutionProject> Projects() => Projects(System.IO.File.ReadAllText(File(SolutionName)));

    /// <summary>The same, of a solution given as text. A project file that is not there is named after its file.</summary>
    public static IReadOnlyList<SolutionProject> Projects(string solution) =>
    [
        .. ProjectPath().Matches(solution)
            .Select(match => match.Groups["path"].Value.Replace('\\', '/'))
            .Where(path => path.StartsWith("src/", StringComparison.Ordinal) || path.StartsWith("tools/", StringComparison.Ordinal))
            .Select(path => new SolutionProject(path, AssemblyNameOf(path))),
    ];

    /// <summary>The assembly of a project that was built beside the tests.</summary>
    public static Assembly Load(SolutionProject project) => Assembly.Load(System.Reflection.AssemblyName.GetAssemblyName(project.BesideTheTests));

    private static string AssemblyNameOf(string projectPath)
    {
        string file = File(projectPath.Split('/'));
        Match named = System.IO.File.Exists(file) ? AssemblyNameElement().Match(System.IO.File.ReadAllText(file)) : Match.Empty;
        return named.Success ? named.Groups["name"].Value.Trim() : Path.GetFileNameWithoutExtension(projectPath);
    }

    private static string FindRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (System.IO.File.Exists(Path.Combine(directory.FullName, SolutionName)))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"{SolutionName} was not found above the test directory.");
    }

    [GeneratedRegex("""<Project\s+Path="(?<path>[^"]+\.csproj)"\s*/?>""")]
    private static partial Regex ProjectPath();

    [GeneratedRegex(@"<AssemblyName>(?<name>[^<]+)</AssemblyName>")]
    private static partial Regex AssemblyNameElement();
}
