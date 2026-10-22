using System.Reflection;
using System.Text.RegularExpressions;
using Bullseye.Control.Host.Api;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The server's problem types and the web app's <c>PROBLEM_…</c> constants are the same set.</summary>
public partial class ProblemTypesTests
{
    // Prettier puts a long value on the next line.
    [GeneratedRegex(@"export const PROBLEM_[A-Z_]+ =\s+'(urn:bullseye:problem:[a-z-]+)';")]
    private static partial Regex WebConstant();

    [Fact]
    public void The_server_and_the_web_app_know_the_same_problem_types()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Bullseye.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        string types = File.ReadAllText(Path.Combine(directory.FullName, "web", "src", "api", "types.ts"));
        string[] web = [.. WebConstant().Matches(types).Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal)];
        string[] server =
        [
            .. typeof(Problems).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.IsLiteral && field.FieldType == typeof(string))
                .Select(field => (string)field.GetRawConstantValue()!)
                .Order(StringComparer.Ordinal),
        ];

        Assert.NotEmpty(web);
        Assert.Equal(server, web);
    }
}
