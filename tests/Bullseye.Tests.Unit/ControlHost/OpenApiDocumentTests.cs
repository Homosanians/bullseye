using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Access;
using Bullseye.Tests.Unit.ControlHost.Integration;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The API contract is the OpenAPI document the server generates, checked in for the web app. The one for programs is checked in for the
/// documentation site, which publishes it. A test fails when a checked-in copy is stale. To update both after changing the API:
/// <c>BULLSEYE_UPDATE_OPENAPI=1 dotnet test tests/Bullseye.Tests.Unit --filter OpenApiDocumentTests</c>
/// and commit <c>web/src/api/openapi.json</c> and <c>docs/public/integration-v1.json</c>.
/// </summary>
public class OpenApiDocumentTests
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private const string ForPrograms = "api/v1/access-tokens/openapi.json";

    private static string CheckedInPath(params string[] path)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Bullseye.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine([directory.FullName, .. path]);
    }

    /// <summary>Compares a document with its checked-in copy, or writes the copy when it is told to. Both are LF, whatever system this runs on.</summary>
    private static async Task AssertCheckedInAsync(string document, params string[] path)
    {
        string generated = JsonNode.Parse(document)!.ToJsonString(Indented).ReplaceLineEndings("\n") + "\n";
        string file = CheckedInPath(path);
        string name = string.Join('/', path);

        if (Environment.GetEnvironmentVariable("BULLSEYE_UPDATE_OPENAPI") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, generated);
            return;
        }

        Assert.True(File.Exists(file), $"{name} is missing. Generate it: BULLSEYE_UPDATE_OPENAPI=1 dotnet test tests/Bullseye.Tests.Unit --filter OpenApiDocumentTests");
        string checkedIn = (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n");
        Assert.True(generated == checkedIn, $"{name} is stale. Regenerate it with BULLSEYE_UPDATE_OPENAPI=1 and commit it.");
    }

    [Fact]
    public async Task The_checked_in_document_is_what_the_server_generates()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        await AssertCheckedInAsync(await host.Client.GetStringAsync("openapi/v1.json"), "web", "src", "api", "openapi.json");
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

    [Fact]
    public async Task The_published_document_for_programs_is_what_the_server_generates()
    {
        await AssertCheckedInAsync((await DocumentForProgramsAsync()).ToJsonString(), "docs", "public", "integration-v1.json");
    }

    [Fact]
    public async Task The_document_for_programs_holds_their_routes_and_no_other()
    {
        JsonNode document = await DocumentForProgramsAsync();

        // The stream's second method is not one OpenAPI knows.
        Assert.Equal(
            RoutesTests.Routes.Select(route => route.Route).Where(route => !route.StartsWith("CONNECT ", StringComparison.Ordinal)).Order(StringComparer.Ordinal),
            Operations(document).Select(operation => operation.Route).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_document_for_programs_says_how_a_token_is_sent_and_which_right_each_route_needs()
    {
        JsonNode document = await DocumentForProgramsAsync();

        KeyValuePair<string, JsonNode?> scheme = Assert.Single(document["components"]!["securitySchemes"]!.AsObject());
        Assert.Equal(("http", "bearer"), ((string)scheme.Value!["type"]!, (string)scheme.Value["scheme"]!));
        Assert.Equal([scheme.Key], document["security"]!.AsArray().Select(needed => Assert.Single(needed!.AsObject()).Key));
        Assert.All(Operations(document), operation =>
        {
            TokenRights needs = RoutesTests.Routes.Single(route => route.Route == operation.Route).Needs;
            Assert.EndsWith(
                needs == TokenRights.None ? "Any token may ask." : $"Needs the right `{TokenRightRules.WireName(needs)}`.",
                (string?)operation.Operation["description"],
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task The_document_for_programs_describes_its_times_and_the_body_it_takes()
    {
        JsonNode document = await DocumentForProgramsAsync();

        JsonNode start = document["components"]!["schemas"]!["IntegrationEvent"]!["properties"]!["start"]!;
        Assert.Equal(("string", "date-time"), ((string)start["type"]!, (string)start["format"]!));
        Assert.NotNull(document["paths"]!["/api/integration/v1/mode"]!["put"]!["requestBody"]);
    }

    [Fact]
    public async Task The_document_for_programs_requires_no_field_that_is_left_out()
    {
        JsonNode document = await DocumentForProgramsAsync();

        Assert.Equal(["id", "cameraId", "source", "kind", "start", "end", "label", "confidence", "foundLater"], Required(document["components"]!["schemas"]!["IntegrationEvent"]!));
        Assert.Equal(["mode"], Required(document["paths"]!["/api/integration/v1/mode"]!["put"]!["requestBody"]!["content"]!["application/json"]!["schema"]!));

        static IEnumerable<string> Required(JsonNode schema) => schema["required"]!.AsArray().Select(name => (string)name!);
    }

    [Fact]
    public async Task The_document_for_programs_says_what_is_answered_as_it_is()
    {
        JsonNode document = await DocumentForProgramsAsync();

        Assert.Equal(["null", "number"], document["components"]!["schemas"]!["IntegrationEvent"]!["properties"]!["confidence"]!["type"]!.AsArray().Select(type => (string)type!));
        Assert.All(["/api/integration/v1/events/{id}/image", "/api/integration/v1/cameras/{id}/image"], path =>
        {
            string schema = (string)document["paths"]![path]!["get"]!["responses"]!["200"]!["content"]!["image/jpeg"]!["schema"]!["$ref"]!;
            Assert.Equal("binary", (string?)document["components"]!["schemas"]![schema.Split('/')[^1]]!["format"]);
        });

        // No name of a class of ours stands in it as a heading.
        Assert.Equal(["Integration"], document["tags"]!.AsArray().Select(tag => (string)tag!["name"]!));
    }

    /// <summary>The document as an administrator downloads it, on a server that does not serve the app's own.</summary>
    private static async Task<JsonNode> DocumentForProgramsAsync()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options => options with { ExposeOpenApi = false });
        await host.SignInAsync();
        using HttpResponseMessage answer = await host.Client.GetAsync(ForPrograms);
        Assert.Equal((HttpStatusCode.OK, "application/json"), (answer.StatusCode, answer.Content.Headers.ContentType?.MediaType));
        return JsonNode.Parse(await answer.Content.ReadAsStringAsync())!;
    }

    private static IEnumerable<(string Route, JsonObject Operation)> Operations(JsonNode document) =>
        document["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject().Select(operation =>
            ($"{operation.Key.ToUpperInvariant()} {path.Key.TrimStart('/')}", operation.Value!.AsObject())));
}
