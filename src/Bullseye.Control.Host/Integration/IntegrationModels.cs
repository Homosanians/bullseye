using System.Text.Json.Serialization;

namespace Bullseye.Control.Host.Integration;

// What the API for programs answers. These are types of its own: the app's models gain a field with any change of a screen, and here a field
// is a promise. Inside this version one may be added, and none renamed or taken away.

/// <summary>What the token that asks may do.</summary>
/// <param name="Rights">The rights by their wire names.</param>
/// <param name="AllCameras">It reaches every camera, later ones too; <paramref name="Cameras"/> is null then.</param>
/// <param name="Cameras">
/// The ids of the cameras it reaches. An empty list is none, as for a token without the right to read. An added module is told them whatever its
/// rights, as it sends events of them too.
/// </param>
/// <param name="Expires">When it ends; null for never.</param>
/// <param name="Version">The version of this API.</param>
public sealed record IntegrationTokenModel(string Name, IReadOnlyList<string> Rights, bool AllCameras, IReadOnlyList<string>? Cameras, DateTimeOffset? Expires, string Version);

/// <summary>A camera the token may read.</summary>
/// <param name="Online">Its picture reaches the server now.</param>
/// <param name="Recording">It is being recorded now.</param>
public sealed record IntegrationCamera(string Id, string Name, bool Online, bool Recording);

/// <summary>The cameras the token may read.</summary>
public sealed record IntegrationCameras(IReadOnlyList<IntegrationCamera> Items);

/// <summary>An event of a camera.</summary>
/// <param name="Source">
/// Who saw it: <c>onvif_profile_t</c>, <c>onvif_profile_m</c>, <c>server_motion</c>, <c>server_analytics</c>, or <c>system</c> for trouble with
/// the camera itself, such as <c>camera_offline</c>.
/// </param>
/// <param name="End">When it ended; null while it goes on. Of a <c>system</c> event it can go back to null: the trouble has returned.</param>
/// <param name="Label">What kind of object it is about; null when that is not known, or is what <paramref name="Subject"/> tells.</param>
/// <param name="Confidence">From 0 to 1; null when none was given, or it would tell something of a withheld subject.</param>
/// <param name="FoundLater">Found when a recording was looked at again: it was never live. False does not say that it was live.</param>
/// <param name="Subject">Who or what was recognised; left out when nothing was, or it may not be told.</param>
/// <param name="SubjectWithheld">
/// True when the token may not be told whom or what an event of this kind is about, recognised or not; left out otherwise.
/// </param>
public sealed record IntegrationEvent(
    string Id,
    string CameraId,
    string Source,
    string Kind,
    DateTimeOffset Start,
    DateTimeOffset? End,
    string? Label,
    double? Confidence,
    bool FoundLater,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EventSubject? Subject,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? SubjectWithheld);

/// <summary>Who or what an event is about, by name.</summary>
/// <param name="Kind"><c>person</c> or <c>plate</c>, or what a later module recognises.</param>
/// <param name="Text">The person's name, the plate's text.</param>
public sealed record EventSubject(string Kind, string Text);

/// <summary>A message of the stream. The document for programs holds it by this name.</summary>
/// <param name="Type"><c>hello</c> first, <c>event</c>, <c>live</c> once what was missed has been sent, <c>heartbeat</c> when nothing was to say.</param>
/// <param name="At">The server's time as it was sent.</param>
/// <param name="Cursor">Where to go on from when the line is cut after this message.</param>
/// <param name="Event">The event as it is now; only in an <c>event</c>.</param>
/// <param name="Replayed">True for an event that had changed before the stream was opened: nothing is to be done about it now. Left out otherwise.</param>
public sealed record IntegrationMessage(
    string Type,
    DateTimeOffset At,
    string Cursor,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IntegrationEvent? Event,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Replayed);

/// <summary>A page of events.</summary>
/// <param name="Cursor">Where to go on reading what changed. It is good also when the page is empty.</param>
/// <param name="More">There is a next page. Of a very long run of changes a page can be empty and have a next one all the same.</param>
/// <param name="Oldest">When the oldest event began that is kept and the token may see; null when there is none.</param>
public sealed record IntegrationEvents(IReadOnlyList<IntegrationEvent> Items, string Cursor, bool More, DateTimeOffset? Oldest);

/// <summary>Whether the house is on Home or Away. Who switched it is not told.</summary>
/// <param name="Mode"><c>home</c> or <c>away</c>.</param>
/// <param name="Until">When the schedule next changes the mode, or ends what was switched by hand; null when nothing but a switch by hand will.</param>
/// <param name="Manual">True when it was switched by hand, false when it is what the schedule says.</param>
public sealed record IntegrationMode(string Mode, DateTimeOffset? Until, bool Manual);

/// <summary>A switch by hand.</summary>
/// <param name="Mode"><c>home</c> or <c>away</c>.</param>
/// <param name="Hold"><c>schedule</c>, the default: until the schedule next changes the mode. <c>indefinite</c>: until it is switched again.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IntegrationModeSwitch(string? Mode, string? Hold = null);
