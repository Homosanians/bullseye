using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The permission names the server sends (an admin's session lists them all) are the web app's <c>PERMISSIONS</c>, in the same order. A name the
/// server sent and the app did not list once refused every admin's session (PR 429), so a new permission changes both in one go.
/// </summary>
public partial class PermissionWireContractTests
{
    [Fact]
    public void The_servers_permission_names_are_the_web_apps_list()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Bullseye.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        string types = File.ReadAllText(Path.Combine(directory.FullName, "web", "src", "api", "types.ts"));
        Match list = PermissionsList().Match(types);
        Assert.True(list.Success, "web/src/api/types.ts has no `export const PERMISSIONS = [...] as const;`.");
        string[] web = [.. Quoted().Matches(list.Groups[1].Value).Select(match => match.Groups[1].Value)];

        Assert.Equal(PermissionRules.WireNames(Permissions.All), web);
    }

    [GeneratedRegex(@"export const PERMISSIONS = \[(.*?)\] as const;", RegexOptions.Singleline)]
    private static partial Regex PermissionsList();

    [GeneratedRegex(@"^\s*'([A-Za-z]+)',", RegexOptions.Multiline)]
    private static partial Regex Quoted();
}
