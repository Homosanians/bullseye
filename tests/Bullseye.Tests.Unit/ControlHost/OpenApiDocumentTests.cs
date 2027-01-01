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
/// and commit <c>web/src/api/openapi.json</c> and <c>docs/public/integration-v1.json</c> and <c>docs/public/integration-preview.json</c>.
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

    [Fact]
    public async Task The_document_for_programs_says_which_refusals_a_route_has_and_what_is_in_them()
    {
        JsonNode document = await DocumentForProgramsAsync();

        string stream = (string)document["paths"]!["/api/integration/v1/events/stream"]!["get"]!["description"]!;
        Assert.All(["4401", "4403"], code => Assert.Contains(code, stream, StringComparison.Ordinal));

        // A route that needs a right refuses for the want of one, and every route an added module that may do nothing now.
        Assert.All(Operations(document), operation => Assert.NotNull(operation.Operation["responses"]!["403"]));

        JsonNode problem = document["components"]!["schemas"]!["ProblemDetails"]!["properties"]!;
        Assert.Equal("string", (string?)problem["cursor"]?["type"]);
        Assert.Equal("string", (string?)problem["right"]?["type"]);
        Assert.Contains("module", (string?)problem["right"]!["description"], StringComparison.Ordinal);
        Assert.Equal(["path", "message"], problem["errors"]?["items"]?["properties"]?.AsObject().Select(field => field.Key) ?? []);
        Assert.Equal(
            ["not_allowed_yet", "module_off", "developer_mode_off", "right_missing", "over_limit"],
            problem["reason"]?["enum"]?.AsArray().Select(reason => (string?)reason) ?? []);
        Assert.All(["cursor", "right", "errors", "reason"], field => Assert.False(string.IsNullOrEmpty((string?)problem[field]!["description"])));
    }

    [Fact]
    public async Task The_document_for_programs_names_the_headers_where_they_are_answered()
    {
        JsonNode document = await DocumentForProgramsAsync();

        Assert.All(Operations(document), operation =>
        {
            JsonObject answers = operation.Operation["responses"]!.AsObject();
            bool picture = operation.Route.EndsWith("/image", StringComparison.Ordinal);
            Assert.Equal(picture ? "date-time" : null, (string?)Header(answers["200"], "X-Bullseye-Picture-At")?["schema"]?["format"]);
            Assert.Equal("integer", (string?)Header(answers["429"], "Retry-After")?["schema"]?["type"]);
            Assert.Equal(picture ? "integer" : null, (string?)Header(answers["409"], "Retry-After")?["schema"]?["type"]);
            Assert.Equal(picture ? "integer" : null, (string?)Header(answers["503"], "Retry-After")?["schema"]?["type"]);
        });

        static JsonNode? Header(JsonNode? answer, string name) => answer?["headers"]?[name];
    }

    [Fact]
    public async Task The_document_for_programs_says_what_may_be_asked()
    {
        JsonNode document = await DocumentForProgramsAsync();

        JsonNode mode = document["paths"]!["/api/integration/v1/mode"]!["put"]!["requestBody"]!["content"]!["application/json"]!["schema"]!["properties"]!;
        Assert.Equal(("string", "home, away"), ((string?)Text(mode["mode"]!["type"]), Values(mode["mode"]!)));
        Assert.Equal(("string", "schedule, indefinite"), ((string?)Text(mode["hold"]!["type"]), Values(mode["hold"]!)));

        JsonNode[] asked = [.. Operations(document).SelectMany(operation => operation.Operation["parameters"]?.AsArray() ?? []).Where(parameter => (string)parameter!["in"]! == "query").OfType<JsonNode>()];
        Assert.Equal(["after", "at", "before", "camera", "from", "kind", "limit", "to"], asked.Select(parameter => (string)parameter["name"]!).Distinct().Order(StringComparer.Ordinal));
        Assert.All(asked, parameter => Assert.False(string.IsNullOrEmpty((string?)parameter["description"]), $"{parameter["name"]} is not described."));
        Assert.All(asked.Where(parameter => (string)parameter["name"]! is "from" or "to" or "at"), parameter => Assert.Equal("date-time", (string?)parameter["schema"]!["format"]));
        JsonNode limit = asked.Single(parameter => (string)parameter["name"]! == "limit")["schema"]!;
        Assert.Equal(("integer", "1", "100"), ((string?)Text(limit["type"]), limit["minimum"]?.ToJsonString(), limit["maximum"]?.ToJsonString()));

        static JsonValue? Text(JsonNode? type) => type as JsonValue;
        static string Values(JsonNode schema) => string.Join(", ", (schema["enum"]?.AsArray() ?? []).Select(value => (string?)value));
    }

    [Fact]
    public async Task The_document_for_programs_describes_the_messages_of_the_stream()
    {
        JsonNode document = await DocumentForProgramsAsync();

        JsonNode? message = document["components"]!["schemas"]!["IntegrationMessage"];
        Assert.NotNull(message);
        Assert.Equal(["type", "at", "cursor", "event", "replayed"], message["properties"]!.AsObject().Select(field => field.Key));
        Assert.Equal(["type", "at", "cursor"], message["required"]!.AsArray().Select(field => (string)field!));
        Assert.Contains("#/components/schemas/IntegrationEvent\"", message["properties"]!["event"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("`IntegrationMessage`", (string?)document["paths"]!["/api/integration/v1/events/stream"]!["get"]!["description"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_checked_in_preview_document_is_what_the_server_generates()
    {
        await AssertCheckedInAsync((await PreviewDocumentAsync()).ToJsonString(), "docs", "public", "integration-preview.json");
    }

    [Fact]
    public async Task Every_preview_route_says_it_may_change()
    {
        JsonNode preview = await PreviewDocumentAsync();

        Assert.Equal(
            ["GET api/integration/preview/module/channel", "GET api/integration/preview/module/state", "PUT api/integration/preview/module/manifest"],
            Operations(preview).Select(operation => operation.Route).Order(StringComparer.Ordinal));
        string channel = (string)preview["paths"]!["/api/integration/preview/module/channel"]!["get"]!["description"]!;
        Assert.All(["4401", "4409", "`ModuleChannelMessage`"], told => Assert.Contains(told, channel, StringComparison.Ordinal));
        Assert.All(["try again slowly, every few minutes", "Keep reading", "30 seconds"], told => Assert.Contains(told, channel, StringComparison.Ordinal));
        Assert.All(Operations(preview), operation => Assert.Contains("try again slowly, every few minutes", (string?)operation.Operation["responses"]!["401"]!["description"], StringComparison.Ordinal));
        Assert.Equal(["type"], preview["components"]!["schemas"]!["ModuleChannelMessage"]!["required"]!.AsArray().Select(name => (string)name!));
        Assert.Equal("preview", (string?)preview["info"]!["version"]);
        Assert.Contains("may still change", (string?)preview["info"]!["description"], StringComparison.Ordinal);
        Assert.All(Operations(preview), operation =>
        {
            Assert.StartsWith("Preview: this address may still change.", (string?)operation.Operation["description"], StringComparison.Ordinal);
            Assert.All(["401", "429"], status => Assert.NotNull(operation.Operation["responses"]![status]));

            // Open to a module wherever it stands, and no right is asked: nothing is left to forbid.
            Assert.Null(operation.Operation["responses"]!["403"]);
        });

        // A problem is described by what these addresses answer, and not by what v1 does.
        JsonObject problem = preview["components"]!["schemas"]!["ProblemDetails"]!["properties"]!.AsObject();
        Assert.False(problem.ContainsKey("right") || problem.ContainsKey("cursor"));
        Assert.Equal(["over_limit"], problem["reason"]!["enum"]!.AsArray().Select(reason => (string)reason!));

        // Their own document has them and no other does.
        Assert.DoesNotContain("preview", (await DocumentForProgramsAsync()).ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("module's key", (string?)Assert.Single(preview["components"]!["securitySchemes"]!.AsObject()).Value!["description"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_preview_document_describes_the_manifest_as_its_schema_does()
    {
        JsonNode sent = (await PreviewDocumentAsync())["paths"]!["/api/integration/preview/module/manifest"]!["put"]!["requestBody"]!["content"]!["application/json"]!["schema"]!;
        JsonNode form = JsonNode.Parse(await File.ReadAllTextAsync(CheckedInPath("src", "Bullseye.Contracts", "module-package.schema.json")))!;

        Assert.Equal(Fields(form), Fields(sent));
        Assert.Equal(Fields(form["properties"]!["events"]!["items"]!), Fields(sent["properties"]!["events"]!["items"]!));

        static (string All, string Required) Fields(JsonNode schema) => (
            string.Join(',', schema["properties"]!.AsObject().Select(field => field.Key).Order(StringComparer.Ordinal)),
            string.Join(',', schema["required"]!.AsArray().Select(name => (string)name!).Order(StringComparer.Ordinal)));
    }

    private static async Task<JsonNode> PreviewDocumentAsync()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        return JsonNode.Parse(await host.Client.GetStringAsync("openapi/integration-preview.json"))!;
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
