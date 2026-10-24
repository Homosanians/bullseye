using System.Reflection;
using System.Text.RegularExpressions;
using Bullseye.Control.Host.Api;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The server's problem types and the web app's <c>PROBLEM_…</c> constants are the same set.</summary>
public partial class ProblemTypesTests
{
    /// <summary>
    /// Problem types the web contract (Phase 1b Task 4) declares before the server task that answers
    /// them has landed. Each server task removes its own here, as it removes its routes from
    /// <c>NOT_YET_SERVED</c> in <c>contract.test.ts</c>.
    /// </summary>
    private static readonly string[] NotYetServed =
    [
        "urn:bullseye:problem:cannot-delete-yourself", // Task 9
        "urn:bullseye:problem:case-full", // Task 18
        "urn:bullseye:problem:clip-too-long", // Task 18
        "urn:bullseye:problem:clock-sync-off", // Task 34
        "urn:bullseye:problem:invite-not-valid", // Task 9
        "urn:bullseye:problem:last-admin", // Task 9
        "urn:bullseye:problem:mail-not-configured", // Task 16
        "urn:bullseye:problem:password-change-required", // Task 9
        "urn:bullseye:problem:push-endpoint-refused", // Task 17
        "urn:bullseye:problem:share-not-valid", // Task 19
        "urn:bullseye:problem:share-viewers-full", // Task 19
    ];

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
        // A type the server answers must leave the list; every listed type must still be one the web app knows.
        Assert.Empty(NotYetServed.Intersect(server, StringComparer.Ordinal));
        Assert.Empty(NotYetServed.Except(web, StringComparer.Ordinal));
        string[] served = [.. web.Except(NotYetServed, StringComparer.Ordinal)];
        Assert.Equal(server, served);
    }
}
