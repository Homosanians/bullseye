using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Tests.Unit.ControlHost.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost.Modules;

/// <summary>An <see cref="IntegrationWorld"/> with developer mode on, and what a module's program sends and reads there.</summary>
internal sealed partial class ModuleWorld : IAsyncDisposable
{
    public const string Root = "api/integration/preview/module", Manifest = Root + "/manifest", State = Root + "/state", Channel = Root + "/channel";

    private ModuleWorld(IntegrationWorld world) => World = world;

    public IntegrationWorld World { get; }

    public AddedModuleStore Store => World.Host.Services.GetRequiredService<AddedModuleStore>();

    public AddedModules Modules => World.Host.Services.GetRequiredService<AddedModules>();

    public static async Task<ModuleWorld> StartAsync()
    {
        var world = new ModuleWorld(await IntegrationWorld.StartAsync(modules: false));
        world.Store.SetDeveloperMode(true);
        return world;
    }

    /// <summary>A module a person added and no program has spoken for yet.</summary>
    public (long Number, HttpClient Program) Added()
    {
        (AddedModule module, string key) = Store.Add(World.Admin);
        return (module.Number, World.Program(key));
    }

    /// <summary>A module that sent its manifest and was allowed what it asks for, on every camera when none is named.</summary>
    public async Task<(long Number, HttpClient Program)> AllowedAsync(string? manifest = null, params string[]? cameras)
    {
        (long number, HttpClient program) = Added();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(program, manifest ?? Text())).Status);
        Allow(number, cameras is { Length: > 0 } ? cameras : null);
        return (number, program);
    }

    public static string KeyOf(HttpClient program) => program.DefaultRequestHeaders.Authorization!.Parameter!;

    public void Allow(long number, IReadOnlyList<string>? cameras = null) =>
        Assert.Equal(AllowOutcome.Done, Modules.Allow(number, Find(number).Revision, cameras, World.Admin));

    public AddedModule Find(long number) => Modules.Find(ModuleSource.Of(number))!;

    public static string Text(string rights = "\"send_events\"", string name = "Door contact", string id = "door_contact", string version = "0.1.0", string kind = "door_open") => $$"""
        { "schema": 1, "id": "{{id}}", "version": "{{version}}", "name": { "en": "{{name}}" }, "author": "Jane Example", "rights": [{{rights}}],
          "events": [ { "kind": "{{kind}}", "name": { "en": "Door opened" } } ] }
        """;

    public static Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient program, string manifest) => SendAsync(program, Json(Encoding.UTF8.GetBytes(manifest)));

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient program, HttpContent manifest)
    {
        using HttpResponseMessage response = await program.PutAsync(Manifest, manifest);
        return await UsersApiTests.ReadAsync(response);
    }

    public static ByteArrayContent Json(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    public static async Task<JsonElement> StateAsync(HttpClient program)
    {
        using HttpResponseMessage response = await program.GetAsync(State);
        (HttpStatusCode status, JsonElement body) = await UsersApiTests.ReadAsync(response);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    /// <summary>An answer as it came but for the trace id, which is made up for each request.</summary>
    public static async Task<string> RawAsync(HttpClient client, HttpMethod method, string path)
    {
        using var request = new HttpRequestMessage(method, path);
        if (method == HttpMethod.Put)
        {
            request.Content = Json("{}"u8.ToArray());
        }

        using HttpResponseMessage response = await client.SendAsync(request);
        return $"{(int)response.StatusCode} {response.Headers.RetryAfter} {TraceId().Replace(await response.Content.ReadAsStringAsync(), string.Empty)}";
    }

    [GeneratedRegex("\"traceId\":\"[0-9a-f-]+\"")]
    private static partial Regex TraceId();

    public static string[] Strings(JsonElement state, string property) => [.. state.GetProperty(property).EnumerateArray().Select(each => each.GetString()!)];

    public static (string Status, string? Reason) Standing(JsonElement state) => (state.GetProperty("status").GetString()!, state.GetProperty("reason").GetString());

    public static string[] Paths(JsonElement holder, string property) => [.. holder.GetProperty(property).EnumerateArray().Select(each => each.GetProperty("path").GetString()!)];

    public ValueTask DisposeAsync() => World.DisposeAsync();
}
