using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The API contract is the OpenAPI document the server generates, checked in for the web app.
/// This test fails when the checked-in copy is stale. To update it after changing the API:
/// <c>BULLSEYE_UPDATE_OPENAPI=1 dotnet test tests/Bullseye.Tests.Unit --filter OpenApiDocumentTests</c>
/// and commit <c>web/src/api/openapi.json</c>.
/// </summary>
public class OpenApiDocumentTests
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static string CheckedInPath()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Bullseye.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "web", "src", "api", "openapi.json");
    }

    [Fact]
    public async Task The_checked_in_document_is_what_the_server_generates()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        string generated = JsonNode.Parse(await host.Client.GetStringAsync("openapi/v1.json"))!.ToJsonString(Indented).ReplaceLineEndings("\n") + "\n";
        string path = CheckedInPath();

        if (Environment.GetEnvironmentVariable("BULLSEYE_UPDATE_OPENAPI") == "1")
        {
            await File.WriteAllTextAsync(path, generated);
            return;
        }

        Assert.True(File.Exists(path), $"{path} is missing. Generate it: BULLSEYE_UPDATE_OPENAPI=1 dotnet test tests/Bullseye.Tests.Unit --filter OpenApiDocumentTests");
        string checkedIn = (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
        Assert.True(generated == checkedIn, "web/src/api/openapi.json is stale. Regenerate it with BULLSEYE_UPDATE_OPENAPI=1 and commit it.");
    }

    [Fact]
    public async Task The_document_is_the_same_whatever_address_it_was_asked_at()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true);

        await host.SignInAsync();
        string document = await host.Client.GetStringAsync("openapi/v1.json");

        Assert.DoesNotContain("bullseye.test", document, StringComparison.Ordinal);
        Assert.DoesNotContain("testhost", document, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_document_holds_no_example_of_a_password()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        await host.SignInAsync();
        string document = await host.Client.GetStringAsync("openapi/v1.json");

        Assert.DoesNotContain(ControlHostFixture.AdminPassword, document, StringComparison.Ordinal);
        Assert.DoesNotContain("sim-password", document, StringComparison.Ordinal);
        Assert.DoesNotContain("\"example", document, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_document_lists_the_session_routes_with_their_bodies()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        await host.SignInAsync();
        JsonNode document = JsonNode.Parse(await host.Client.GetStringAsync("openapi/v1.json"))!;
        JsonObject paths = document["paths"]!.AsObject();

        // Every later task adds paths; these two are the session's.
        Assert.Contains("/api/v1/session", paths.Select(path => path.Key));
        Assert.Contains("/api/v1/setup", paths.Select(path => path.Key));
        Assert.Equal(["delete", "get", "post"], paths["/api/v1/session"]!.AsObject().Select(operation => operation.Key).Order(StringComparer.Ordinal));
        Assert.NotNull(paths["/api/v1/session"]!["post"]!["requestBody"]);
        Assert.NotNull(paths["/api/v1/setup"]!["post"]!["requestBody"]);
    }

    [Fact]
    public async Task The_document_lists_the_device_and_health_routes_and_the_bodies_of_the_two_that_take_one()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        await host.SignInAsync();
        JsonNode document = JsonNode.Parse(await host.Client.GetStringAsync("openapi/v1.json"))!;
        JsonObject paths = document["paths"]!.AsObject();

        Assert.Equal(["get"], paths["/api/v1/devices"]!.AsObject().Select(operation => operation.Key));
        Assert.Equal(["delete", "patch"], paths["/api/v1/devices/{id}"]!.AsObject().Select(operation => operation.Key).Order(StringComparer.Ordinal));
        Assert.Equal(["put"], paths["/api/v1/devices/{id}/login"]!.AsObject().Select(operation => operation.Key));
        Assert.Equal(["get"], paths["/api/v1/health"]!.AsObject().Select(operation => operation.Key));
        Assert.NotNull(paths["/api/v1/devices/{id}"]!["patch"]!["requestBody"]);
        Assert.NotNull(paths["/api/v1/devices/{id}/login"]!["put"]!["requestBody"]);
    }
}
