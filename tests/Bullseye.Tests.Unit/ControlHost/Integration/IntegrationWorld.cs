using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Control.Host.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>
/// A host with two cameras and the programs that read it with an access token. Everything in it is made up; every value that no answer may
/// hold is spelled in plain ASCII, so it stands in the bytes as it is written here.
/// </summary>
internal sealed partial class IntegrationWorld : IAsyncDisposable
{
    public const string Root = "api/integration/v1";
    public const string One = "cam-1", Two = "cam-2";

    /// <summary>What a camera's record holds and no answer may.</summary>
    public const string Address = "192.0.2.77", Login = "made-up-login", MadeUpPassword = "made-up-password", Serial = "SN-0042-TEST";

    /// <summary>The person and the plate the names right tells of, and the words on the screen no right does.</summary>
    public const string PersonName = "Ada Example", PlateText = "QX7KZ93", Words = "Words for the screen";

    private int _programs;

    private IntegrationWorld(ControlHostFixture host) => Host = host;

    public ControlHostFixture Host { get; }

    public DateTimeOffset Start { get; private set; }

    public EventStore Events => Host.Events;

    public AccessTokens Tokens => Host.Services.GetRequiredService<AccessTokens>();

    public UserRecord Admin => Host.Services.GetRequiredService<AccountStore>().ListUsers()[0];

    public static async Task<IntegrationWorld> StartAsync(Action<IServiceCollection>? services = null, bool modules = true, Action<WebApplication>? routes = null)
    {
        var world = new IntegrationWorld(await ControlHostFixture.StartAsync(all =>
        {
            all.AddSingleton(host => new StreamWaits(host.GetRequiredService<TimeProvider>(), host.GetRequiredService<EventBus>()));
            all.AddSingleton(host => new IntegrationStream(
                host.GetRequiredService<EventStore>(), host.GetRequiredService<EventSubjects>(), host.GetRequiredService<EventCursors>(), host.GetRequiredService<ProgramReads>(),
                host.GetRequiredService<StreamWaits>(), host.GetRequiredService<StreamWaits>(), host.GetRequiredService<IOptions<JsonOptions>>(), host.GetRequiredService<ILoggerFactory>()));
            services?.Invoke(all);
        }, withAdmin: true, https: false, routes: routes));
        world.Start = world.Host.Time.GetUtcNow();
        world.AddCamera(One, "Camera 1");
        world.AddCamera(Two, "Camera 2");
        if (modules)
        {
            world.SwitchModules(true);
        }

        return world;
    }

    /// <summary>
    /// A world whose recorder holds every moment it is asked for, with a keyframe each second, and whose encoder gives
    /// <see cref="FakeStillEncoder.Picture"/>: bytes, and a picture of nothing.
    /// </summary>
    public static async Task<IntegrationWorld> StartWithPicturesAsync(Action<IServiceCollection>? services = null)
    {
        IntegrationWorld world = await StartAsync(all =>
        {
            all.AddSingleton<IStillEncoder>(new FakeStillEncoder());
            services?.Invoke(all);
        });
        world.Host.Media.Still = (_, _, at, head) => head ? StillAnswers.Place(at / 1000 * 1000) : StillAnswers.Bytes(at / 1000 * 1000);
        return world;
    }

    public FakeStillEncoder Encoder => (FakeStillEncoder)Host.Services.GetRequiredService<IStillEncoder>();

    public ProgramPictures Pictures => Host.Services.GetRequiredService<ProgramPictures>();

    /// <summary>From now on a picture is made when the test says so, or when it is over: the host would wait for it.</summary>
    public TaskCompletionSource Hold() => _held = Encoder.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    private TaskCompletionSource? _held;

    public void AddCamera(string id, string name) => Host.Services.GetRequiredService<CameraStore>().Add(
        new CameraRecord(id, name, "CameraSim", "Model " + Serial, Address, new Uri($"http://{Address}/onvif/device_service"), null, null, Host.Time.GetUtcNow()),
        new CameraSecret(Login, MadeUpPassword, new Uri($"rtsp://{Address}/{id}/{Serial}"), null));

    public void SwitchModules(bool on)
    {
        foreach (string camera in new[] { One, Two })
        {
            Host.Services.GetRequiredService<SettingsStore>().SaveCamera(camera, new SettingsLayer { Plates = on, FaceRecognition = on });
        }
    }

    /// <summary>Sets how much programs may ask for, as an administrator does; what is left out stays at its default.</summary>
    public void Limit(int? requests = null, int? images = null, int? streams = null) =>
        Host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { ApiRequestsPerMinute = requests, ApiImagesAtOnce = images, ApiStreamsPerToken = streams });

    /// <summary>Waits until every open stream does nothing but wait for its heartbeat: a test that moves the clock by one does this first.</summary>
    public Task StreamsStandAsync() => Host.Services.GetRequiredService<StreamWaits>().AllStandAsync();

    public EventCursors Cursors => Host.Services.GetRequiredService<EventCursors>();

    /// <summary>The cursor of a change in this journal, or in one of another name.</summary>
    public string CursorAt(long change, string? journal = null) => Cursors.Seal(new EventCursor(journal ?? Events.Changes().Journal, change));

    /// <summary>The number of the change a cursor stands at, which nobody else can read.</summary>
    public long ChangeIn(string cursor) => Cursors.Open(cursor)!.Change;

    public (AccessToken Token, string Key) Token(TokenRights rights, IReadOnlyList<string>? cameras = null, DateTimeOffset? expires = null, string? by = null) =>
        Tokens.Create($"Program {++_programs}", rights, cameras, expires, by ?? Admin.Id, "Ann", out TokenNotMade? why)
        ?? throw new InvalidOperationException($"No token: {why}.");

    /// <summary>A program at an address of its own that sends a key with every request.</summary>
    public HttpClient Program(string key)
    {
        HttpClient client = Host.NewBrowser(IPAddress.Parse(string.Create(CultureInfo.InvariantCulture, $"198.51.100.{20 + _programs}")));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    public HttpClient Program(TokenRights rights, params string[] cameras) => Program(Token(rights, cameras.Length == 0 ? null : cameras).Key);

    /// <summary>An event's id, which sorts by the moment it started.</summary>
    public static string IdAt(DateTimeOffset start, int n) => string.Create(CultureInfo.InvariantCulture, $"{start.ToUnixTimeMilliseconds():x12}{n:x16}");

    /// <summary>An event that began <paramref name="minute"/> minutes after the world did and lasted one.</summary>
    public BoxEvent Event(int minute, string? camera = One, string kind = CameraEventKinds.Vehicle, string source = AnalysisSources.ServerAnalytics, params (string Key, string Value)[] data)
    {
        DateTimeOffset start = Start.AddMinutes(minute);
        return new BoxEvent(IdAt(start, minute), source, kind, camera, EventSeverity.Info, start, start.AddMinutes(1), Words, data.ToDictionary(fact => fact.Key, fact => fact.Value));
    }

    public BoxEvent Put(BoxEvent e, bool past = false)
    {
        Events.Insert(e, past);
        return e;
    }

    /// <summary>Writes an event, or a change of one, and says so as the server does.</summary>
    public BoxEvent Tell(BoxEvent e, bool past = false, bool update = false)
    {
        if (update)
        {
            Events.Update(e, past);
        }
        else
        {
            Events.Insert(e, past);
        }

        Host.Services.GetRequiredService<IEventBus>().Publish(new EventChange(e, update ? EventPhase.Updated : EventPhase.Started));
        return e;
    }

    public BoxEvent Plate(int minute, string camera = One, string text = PlateText) =>
        Event(minute, camera, "plate", data: [(EnrichmentIngest.TextData, text), (EnrichmentIngest.ConfidenceData, "0.910"), (EnrichmentIngest.ObjectData, "object-of-the-plate")]);

    /// <summary>The event of a face that was named, as the faces module writes it.</summary>
    public BoxEvent NamedFace(int minute, string camera = One, string name = PersonName)
    {
        Identity who = Host.Services.GetRequiredService<IdentityStore>().Create("faces", "person", name, "test");
        return Event(minute, camera, "face", data:
            [(FaceIngest.IdentityData, who.Id), (FaceIngest.NameData, name), (EnrichmentIngest.ConfidenceData, "0.870"), (FaceIngest.WordData, "likely"), (EnrichmentIngest.ListsData, "[]")]);
    }

    /// <summary>The event of a face nobody was named for, a suggestion with it: it names someone, and says so as a guess.</summary>
    public BoxEvent UnknownFace(int minute, string camera = One) =>
        Event(minute, camera, "face", data:
            [(FaceIngest.UnknownData, "true"), (FaceIngest.SuggestionData, $$"""{"identityId":"x","name":"{{PersonName}}","confidence":0.4}"""), (EnrichmentIngest.ListsData, "[]")]);

    public static async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(HttpClient program, string path)
    {
        using HttpResponseMessage response = await program.GetAsync($"{Root}/{path}");
        return await UsersApiTests.ReadAsync(response);
    }

    /// <summary>
    /// An answer as it came, refused or not, to be compared with another. The trace id is taken out: it is made up for each request.
    /// </summary>
    public static async Task<string> RawAsync(HttpClient program, string path)
    {
        using HttpResponseMessage response = await program.GetAsync($"{Root}/{path}");
        string body = TraceId().Replace(await response.Content.ReadAsStringAsync(), string.Empty);
        return $"{(int)response.StatusCode} {response.Content.Headers.ContentType} {body}";
    }

    [GeneratedRegex("\"traceId\":\"[0-9a-f-]+\"")]
    private static partial Regex TraceId();

    /// <summary>An answer that is to be 200.</summary>
    public static async Task<JsonElement> OkAsync(HttpClient program, string path)
    {
        (HttpStatusCode status, JsonElement body) = await GetAsync(program, path);
        Assert.True(status == HttpStatusCode.OK, $"{path} -> {(int)status}");
        return body;
    }

    public static string[] Ids(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];

    public static string CursorOf(JsonElement answer) => answer.GetProperty("cursor").GetString()!;

    public ValueTask DisposeAsync()
    {
        _held?.TrySetResult();
        return Host.DisposeAsync();
    }
}
