using System.Net;
using System.Text.Json;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The push of an alert (1d D28): what its payload holds, and that its picture is fetched with the user's session and rights.</summary>
public sealed class AlertPushTests
{
    /// <summary>The push payload of the one alert a person entering the Gate zone sends, and the object it shows.</summary>
    private static async Task<(JsonDocument Payload, Notice Notice, string ObjectId)> AlertAsync(AlertWalk walk)
    {
        await walk.WalkAsync(walk.Track("confirmed", 1), walk.Track("updated", 1, entered: [AlertWalk.GateZone]));
        Notice notice = Assert.Single(walk.Push.Calls).Notice;
        return (JsonDocument.Parse(PushChannel.PayloadFor(notice)), notice, walk.ObjectOf(1).Id);
    }

    [Fact]
    public async Task The_push_carries_no_image_and_the_image_needs_playback_on_the_camera()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        (JsonDocument payload, _, string objectId) = await AlertAsync(walk);

        // The picture is a path on the box, never its bytes: they would pass the browser vendor's push service.
        string image = payload.RootElement.GetProperty("image").GetString()!;
        Assert.Equal($"api/v1/objects/{objectId}/best-frame", image);
        Assert.All(payload.RootElement.EnumerateObject(), property => Assert.True(property.Value.ValueKind != JsonValueKind.String || property.Value.GetString()!.Length < 100, property.Name));

        // The device fetches it with the user's session: playback on the camera answers the picture, live alone is refused.
        using HttpClient vic = walk.Host.NewBrowser(IPAddress.Parse("192.0.2.32"), out _);
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(walk.Host, vic);
        using HttpClient ben = walk.Host.NewBrowser(IPAddress.Parse("192.0.2.31"), out _);
        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(walk.Host, ben);
        using HttpResponseMessage shown = await vic.GetAsync(image);
        using HttpResponseMessage refused = await ben.GetAsync(image);
        Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
        Assert.Equal("image/jpeg", shown.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task The_push_names_the_label_the_zone_and_the_camera()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        (JsonDocument payload, Notice notice, _) = await AlertAsync(walk);
        JsonElement root = payload.RootElement;

        Assert.Equal("Person at the Gate", root.GetProperty("title").GetString());
        Assert.StartsWith("Gate, ", root.GetProperty("body").GetString(), StringComparison.Ordinal);
        Assert.Equal(
            (notice.EventId, "gate", "Gate", "person", "the Gate"),
            (root.GetProperty("eventId").GetString(), root.GetProperty("cameraId").GetString(), root.GetProperty("camera").GetString(), root.GetProperty("label").GetString(), root.GetProperty("zone").GetString()));
        Assert.True(DateTimeOffset.TryParse(root.GetProperty("at").GetString(), out _));
        Assert.Equal("high", PushChannel.UrgencyOf(notice.Trigger));
    }
}
