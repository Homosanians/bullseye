namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>What a profile does with a keyframe request (ONVIF SetSynchronizationPoint).</summary>
public enum KeyframeAnswer
{
    /// <summary>Takes it. A switched stream (<see cref="SwitchedFeed"/>) then sends a keyframe within 0.6 s; the others have one every second anyway.</summary>
    Honoured,

    /// <summary>Takes it, answers that it did, and sends no keyframe: a camera that ignores the request.</summary>
    Ignored,

    /// <summary>Refuses it with a SOAP fault.</summary>
    Refused,
}

/// <summary>One media profile of a simulated camera, and the path of its stream on the simulator's RTSP server.</summary>
public sealed record SimulatedProfile(string Token, string Name, string Encoding, int Width, int Height, int FrameRate, string RtspPath)
{
    /// <summary>What the profile does with a keyframe request.</summary>
    public KeyframeAnswer Keyframes { get; init; } = KeyframeAnswer.Honoured;
}

/// <summary>
/// A simulated camera as ONVIF describes it. The login is the test fixture of
/// tools/CameraSim/mediamtx.yml and protects nothing.
/// </summary>
public sealed record SimulatedCamera(
    string Name,
    string Manufacturer,
    string Model,
    string UserName,
    string Password,
    IReadOnlyList<SimulatedProfile> Profiles)
{
    /// <summary>The port of the first camera. The others follow it, one port each.</summary>
    public const int FirstPort = 8581;

    private const string User = "viewer";
    private const string Secret = "sim-password";

    /// <summary>The scheme of the stream addresses it hands out: rtsp, or rtsps for a camera that offers its streams over TLS.</summary>
    public string StreamScheme { get; init; } = "rtsp";

    /// <summary>False for a camera that answers everything to anyone, and does not look at a login it is sent.</summary>
    public bool RequiresLogin { get; init; } = true;

    /// <summary>
    /// False for an older camera: it refuses GetServices, has no second media service, and so
    /// reports its encoder options through the first one only.
    /// </summary>
    public bool HasSecondMediaService { get; init; } = true;

    /// <summary>
    /// When set, the camera names this host in every address it hands out, whatever host it was
    /// asked on: a camera behind NAT, or one that was configured for another network. Its service
    /// addresses then also name the default HTTP port instead of the port it listens on.
    /// </summary>
    public string? AdvertisedHost { get; init; }

    /// <summary>True for a camera that names its PTZ service on plain HTTP, port 80, on the host it was asked on, whatever scheme and port it is reached by (Dahua does).</summary>
    public bool PtzAdvertisedOnPlainHttp { get; init; }

    /// <summary>True for a camera that keeps its profiles in the second media service only: GetProfiles of the first one is a SOAP fault.</summary>
    public bool RefusesFirstMediaService { get; init; }

    /// <summary>When set, the camera puts this login (<c>user:password</c>, as written) before the host of every stream address it hands out.</summary>
    public string? StreamUserInfo { get; init; }

    /// <summary>
    /// When set, the camera silently holds any frame rate above this one down to it when its encoder is set
    /// (and lists the higher rates as on offer all the same): a camera that clamps, for the read-back to show.
    /// </summary>
    public int? MaxFrameRate { get; init; }

    /// <summary>Resolutions the encoder options list besides the profile's own and its half.</summary>
    public IReadOnlyList<(int Width, int Height)> ExtraResolutions { get; init; } = [];

    /// <summary>True for a camera that ignores the profile in GetVideoEncoderConfigurations of the second media service and lists the encoder configuration of every profile, the first profile's first.</summary>
    public bool ListsEveryEncoderConfiguration { get; init; }

    /// <summary>True for a camera that ignores the profile in GetVideoEncoderConfigurations of the second media service and lists only the first profile's encoder configuration.</summary>
    public bool ListsOnlyFirstEncoderConfiguration { get; init; }

    /// <summary>True for a camera whose second media service lists profiles that name no encoder configuration.</summary>
    public bool Media2ProfilesNameNoEncoder { get; init; }

    /// <summary>True for a camera whose second media service refuses GetProfiles.</summary>
    public bool RefusesMedia2Profiles { get; init; }

    /// <summary>True for a camera that reports every encoder configuration as used by two profiles (UseCount 2).</summary>
    public bool SharedEncoderConfiguration { get; init; }

    /// <summary>True for a camera whose encoder options list no resolution at all.</summary>
    public bool OffersNoResolutions { get; init; }

    /// <summary>When set, setting the encoder to this resolution is refused with a SOAP fault, though the options list it.</summary>
    public (int Width, int Height)? RefusedResolution { get; init; }

    /// <summary>How long the camera takes to answer each request.</summary>
    public TimeSpan AnswerDelay { get; init; }

    /// <summary>True for a camera that accepts the connection and the request and then says nothing.</summary>
    public bool NeverAnswers { get; init; }

    /// <summary>False: no Events service in GetCapabilities and GetServices, and every events call is refused.</summary>
    public bool HasEventsService { get; init; }

    /// <summary>False: CreatePullPointSubscription is a SOAP fault, and Subscribe (Basic Notification) works.</summary>
    public bool HasPullPoint { get; init; } = true;

    /// <summary>False: Subscribe is a SOAP fault.</summary>
    public bool HasBasicNotification { get; init; } = true;

    /// <summary>False: the camera lists and raises the Profile T topics (motion, tamper) and not the Profile M ones (person, vehicle).</summary>
    public bool HasAnalyticsEvents { get; init; } = true;

    /// <summary>True: a new subscription is sent the properties that are on now as Initialized messages at once (as some cameras do); false: nothing until an event, or a synchronization point.</summary>
    public bool InitializedOnSubscribe { get; init; }

    /// <summary>
    /// When set, a PullMessages with nothing to send is held this long, whatever timeout it asked for (as Hikvision firmware holds an empty
    /// pull for its own time); a message that comes in the meantime is still sent at once. Null: the asked timeout, as the standard says.
    /// </summary>
    public TimeSpan? HoldEmptyPull { get; init; }

    /// <summary>True: motion is said twice, as Hikvision does, on VideoSource/MotionAlarm (a property, first) and on the rule-engine motion topic.</summary>
    public bool MotionAlarmToo { get; init; }

    /// <summary>
    /// True: the camera has status properties (processor usage, last reset) that a new subscription and a synchronization point are sent as
    /// Initialized messages with the rest, and that the control path can change.
    /// </summary>
    public bool StatusProperties { get; init; }

    /// <summary>The camera's clock minus real time at start. SetSystemDateAndTime changes it while the camera runs.</summary>
    public TimeSpan ClockOffset { get; init; }

    /// <summary>True: SetSystemDateAndTime and SetNTP answer a SOAP fault, and the clock stays as it is.</summary>
    public bool RefuseClockSet { get; init; }

    /// <summary>What time zone strings the camera takes.</summary>
    public ZoneRuleSupport ZoneRules { get; init; } = ZoneRuleSupport.PosixRule;

    /// <summary>How the camera's PTZ behaves; null for a camera that has no PTZ service at all.</summary>
    public SimulatedPtz? Ptz { get; init; }

    /// <summary>The camera's audio input and audio encoders; null for a camera with no audio source.</summary>
    public SimulatedAudio? Audio { get; init; }

    /// <summary>How many audio outputs (speakers) the camera lists over ONVIF (<c>GetAudioOutputs</c>), each with a G.711 decoder configuration.</summary>
    public int AudioOutputs { get; init; }

    /// <summary>True: GetAudioOutputs and GetAudioDecoderConfigurations answer a NotAuthorized fault, as a viewer account may be refused them.</summary>
    public bool RefusesAudioOutputs { get; init; }

    /// <summary>
    /// The name of the talk variant this camera is (Phase 1e, talk): <c>talk</c> for the ONVIF backchannel, or the simulator name of a
    /// talk profile in the control host's <c>talk-profiles.json</c> (<c>dahua-talk</c>). Null for a camera that takes no voice.
    /// </summary>
    public string? TalkVariant { get; init; }

    public static SimulatedCamera Cam1 { get; } = new("Sim cam1", "CameraSim", "H264 Dual", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H264", 1280, 720, 25, "cam1/main"),
        new SimulatedProfile("sub", "Sub stream", "H264", 640, 360, 25, "cam1/sub"),
    ])
    {
        Audio = SimulatedAudio.Cam1,
    };

    public static SimulatedCamera Cam2 { get; } = new("Sim cam2", "CameraSim", "H265 Dual", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H265", 1280, 720, 25, "cam2/main"),
        new SimulatedProfile("sub", "Sub stream", "H265", 640, 360, 25, "cam2/sub"),
    ])
    {
        Audio = SimulatedAudio.Cam2,
    };

    /// <summary>A camera with no audio source at all: the H.265 stream of mute/main.</summary>
    public static SimulatedCamera Mute { get; } = new("Sim mute", "CameraSim", "H265 Mute", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H265", 640, 360, 25, "mute/main"),
    ]);

    /// <summary>A camera that offers G.726 audio only: the H.264 stream of audio726/main, with G.726 at 32 kbit/s.</summary>
    public static SimulatedCamera Porch { get; } = new("Sim porch", "CameraSim", "H264 G726", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H264", 640, 360, 25, "audio726/main"),
    ])
    {
        Audio = SimulatedAudio.Porch,
    };

    /// <summary>One profile only, and its RTSP path asks for the same login.</summary>
    public static SimulatedCamera Secure { get; } = new("Sim secure", "CameraSim", "H264 Single", User, Secret,
    [
        new SimulatedProfile("main", "Only stream", "H264", 640, 360, 25, "secure/main"),
    ]);

    /// <summary>
    /// Shaped like the no-name units of the media-libraries decision record: the
    /// manufacturer string is "H264" whatever the codec, the name it announces says nothing,
    /// and after the two H.265 video profiles comes a third, a JPEG snapshot with no stream
    /// behind its address.
    /// </summary>
    /// <remarks>
    /// The probe data records that such a third profile exists and that it is a JPEG snapshot.
    /// It does not record what a real unit returns as that profile's stream address, so the
    /// address the simulator hands out for it (an RTSP path that nothing serves) is an assumption.
    /// </remarks>
    public static SimulatedCamera NoName { get; } = new("NVT IPC-model", "H264", "IPC_SIM98566_S38", User, Secret,
    [
        new SimulatedProfile("mainStream", "mainStream", "H265", 1280, 720, 25, "cam2/main"),
        new SimulatedProfile("subStream", "subStream", "H265", 640, 360, 25, "cam2/sub"),
        new SimulatedProfile("snapStream", "snapStream", "JPEG", 640, 360, 1, "noname/snap"),
    ]);

    /// <summary>Asks for no login, and is old: no second media service.</summary>
    public static SimulatedCamera Open { get; } = new("Sim open", "CameraSim", "H264 Open", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H264", 1280, 720, 25, "cam1/main"),
        new SimulatedProfile("sub", "Sub stream", "H264", 640, 360, 25, "cam1/sub"),
    ])
    {
        RequiresLogin = false,
        HasSecondMediaService = false,
    };

    /// <summary>Hands out addresses on a host nobody can reach, from the documentation range.</summary>
    public static SimulatedCamera Elsewhere { get; } = new("Sim elsewhere", "CameraSim", "H264 Elsewhere", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H264", 1280, 720, 25, "cam1/main"),
        new SimulatedProfile("sub", "Sub stream", "H264", 640, 360, 25, "cam1/sub"),
    ])
    {
        AdvertisedHost = "192.0.2.77",
    };

    /// <summary>Takes two seconds over every answer.</summary>
    public static SimulatedCamera Slow { get; } = new("Sim slow", "CameraSim", "H264 Slow", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H264", 1280, 720, 25, "cam1/main"),
        new SimulatedProfile("sub", "Sub stream", "H264", 640, 360, 25, "cam1/sub"),
    ])
    {
        AnswerDelay = TimeSpan.FromSeconds(2),
    };

    /// <summary>Takes the request and never answers it.</summary>
    public static SimulatedCamera Silent { get; } = new("Sim silent", "CameraSim", "H264 Silent", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H264", 1280, 720, 25, "cam1/main"),
    ])
    {
        NeverAnswers = true,
    };

    /// <summary>
    /// A keyframe only every 15 s on both streams (H.264, 25 fps), as some cameras and smart codecs
    /// send; it honours a keyframe request on both, with a keyframe within 0.6 s (see
    /// <see cref="SwitchedFeed"/>).
    /// </summary>
    public static SimulatedCamera Gop15 { get; } = new("Sim gop15", "CameraSim", "H264 GOP15", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H264", 1280, 720, 25, "gop15/main"),
        new SimulatedProfile("sub", "Sub stream", "H264", 640, 360, 25, "gop15/sub"),
    ]);

    /// <summary>
    /// The same long group of pictures, from a camera that ignores a keyframe request on its main
    /// stream (it says it took it) and refuses it on its sub stream (a SOAP fault).
    /// </summary>
    public static SimulatedCamera Deaf15 { get; } = new("Sim deaf15", "CameraSim", "H264 GOP15 Deaf", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H264", 1280, 720, 25, "deaf15/main") { Keyframes = KeyframeAnswer.Ignored },
        new SimulatedProfile("sub", "Sub stream", "H264", 640, 360, 25, "deaf15/sub") { Keyframes = KeyframeAnswer.Refused },
    ]);

    /// <summary>
    /// The port of <see cref="Moved"/>: one of the ports cameras serve ONVIF on other than 80, and
    /// not one of the range of <see cref="ByPort"/>. It does not follow the first port.
    /// </summary>
    public const int MovedPort = 8899;

    /// <summary>
    /// Cam1 again, on <see cref="MovedPort"/>: a camera whose ONVIF service is not on port 80, for
    /// adding a camera by its address alone, without a port.
    /// </summary>
    public static SimulatedCamera Moved { get; } = Cam1 with { Name = "Sim moved", Model = "H264 Moved" };

    /// <summary>Cam1 with its own ONVIF login put before the host of its stream addresses (taken out, nothing more kept).</summary>
    public static SimulatedCamera SameLoginInLink { get; } = Cam1 with { Name = "Sim same login in link", Model = "H264 Linked", StreamUserInfo = $"{User}:{Secret}" };

    /// <summary>
    /// Cam1 whose stream addresses carry another login than its ONVIF one, in their query (decision
    /// 39: kept as the streams' own login). The password holds an '&amp;', percent-encoded.
    /// </summary>
    public static SimulatedCamera OtherLoginInLink { get; } = Cam1 with
    {
        Name = "Sim other login in link",
        Model = "H264 Linked Other",
        Profiles =
        [
            new SimulatedProfile("main", "Main stream", "H264", 1280, 720, 25, "cam1/main?user=streamer&pwd=stream%26pass"),
            new SimulatedProfile("sub", "Sub stream", "H264", 640, 360, 25, "cam1/sub?user=streamer&pwd=stream%26pass"),
        ],
    };

    /// <summary>A camera whose stream address names a login placeholder of its own: never filled, refused.</summary>
    public static SimulatedCamera PlaceholderInLink { get; } = Cam1 with
    {
        Name = "Sim placeholder in link",
        Profiles = [new SimulatedProfile("main", "Main stream", "H264", 1280, 720, 25, "cam1/main?pwd={password}")],
    };

    /// <summary>
    /// The port of <see cref="Https"/>: the HTTPS port cameras serve ONVIF on that the wizard tries
    /// without being told. It does not follow the first port.
    /// </summary>
    public const int HttpsPort = 8443;

    /// <summary>
    /// Cam1 again, over HTTPS on <see cref="HttpsPort"/> with a self-signed certificate made when the
    /// simulator starts: a camera whose certificate is trusted on first use.
    /// </summary>
    public static SimulatedCamera Https { get; } = Cam1 with { Name = "Sim https", Model = "H264 Https" };

    /// <summary>
    /// The port of <see cref="Dahua"/>: its own HTTPS port, like the HTTPS camera's, made at start with the
    /// same self-signed certificates. It does not follow the first port.
    /// </summary>
    public const int DahuaPort = 8444;

    /// <summary>
    /// A Dahua-shaped camera (the shape Amcrest and Lorex units share): ONVIF over HTTPS, one H.265 main
    /// profile named as Dahua names them, and a <c>cam/realmonitor</c> stream address with the query
    /// Dahua writes. The stream path is served by mediamtx.yml (its query is not part of a path there).
    /// </summary>
    public static SimulatedCamera Dahua { get; } = new("Sim dahua", "Dahua", "DH-IPC-SIM-H265", User, Secret,
    [
        new SimulatedProfile("MediaProfile00000", "MediaProfile_Channel1_MainStream", "H265", 1280, 720, 25, "cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif"),
    ]);

    /// <summary>
    /// A cheap unit of the Xiongmai (XMeye) kind, as one reads on the net: ONVIF on <see cref="MovedPort"/>'s kind of
    /// port, and a stream address that writes its login into the path, <c>user=…_password=…_channel=1_stream=0.sdp?real_stream</c>.
    /// The login is the simulator's own and protects nothing; nothing serves the address (the unit tests read it).
    /// </summary>
    public static SimulatedCamera NvtPathLogin { get; } = new("NVT", "H264", "IPC_SIM_XM", User, Secret,
    [
        new SimulatedProfile("000", "Main", "H264", 1280, 720, 25, $"user={User}_password={Secret}_channel=1_stream=0.sdp?real_stream"),
        new SimulatedProfile("001", "Sub", "H264", 640, 360, 25, $"user={User}_password={Secret}_channel=1_stream=1.sdp?real_stream"),
    ]);

    /// <summary>The port of <see cref="Clamp"/>. It does not follow the first port.</summary>
    public const int ClampPort = 8445;

    /// <summary>The port of <see cref="Picky"/>. It does not follow the first port.</summary>
    public const int PickyPort = 8446;

    /// <summary>Cam1 whose encoder holds the frame rate down to 15 fps whatever it is set to, and says nothing of it.</summary>
    public static SimulatedCamera Clamp { get; } = Cam1 with { Name = "Sim clamp", Model = "H264 Clamp", MaxFrameRate = 15 };

    /// <summary>Cam1 that lists 2560×1440 among the resolutions of its main stream and refuses to be set to it.</summary>
    public static SimulatedCamera Picky { get; } = Cam1 with
    {
        Name = "Sim picky",
        Model = "H264 Picky",
        ExtraResolutions = [(2560, 1440)],
        RefusedResolution = (2560, 1440),
    };

    /// <summary>The port of <see cref="PtzFull"/>; the other PTZ cameras follow it, one port each. They do not follow the first port.</summary>
    public const int PtzFirstPort = 8452;

    /// <summary>Cam1 with a PTZ that does everything: position, absolute and relative moves (also in the field-of-view space), presets with names, a working home.</summary>
    public static SimulatedCamera PtzFull { get; } = Cam1 with { Name = "Sim ptz", Model = "H264 PTZ", Ptz = new SimulatedPtz() };

    /// <summary>A PTZ with fixed preset slots that drop the name they are given, as many cameras do.</summary>
    public static SimulatedCamera PtzFixedSlots { get; } = Cam1 with { Name = "Sim ptz fixed slots", Model = "H264 PTZ Fixed", Ptz = new SimulatedPtz { DropsPresetNames = true } };

    /// <summary>A PTZ that reports no position and takes no absolute move: moves, presets and home cannot be checked by position.</summary>
    public static SimulatedCamera PtzBlind { get; } = Cam1 with { Name = "Sim ptz blind", Model = "H264 PTZ Blind", Ptz = new SimulatedPtz { ReportsPosition = false, SupportsAbsolute = false, FovTranslation = false } };

    /// <summary>A PTZ whose node says it has a home position, and whose home calls succeed and do nothing.</summary>
    public static SimulatedCamera PtzHomeLies { get; } = Cam1 with { Name = "Sim ptz home lies", Model = "H264 PTZ Home", Ptz = new SimulatedPtz { HomeDoesNothing = true } };

    /// <summary>A PTZ that moves and reports its position but refuses to save or remove presets.</summary>
    public static SimulatedCamera PtzReadOnly { get; } = Cam1 with { Name = "Sim ptz read only", Model = "H264 PTZ ReadOnly", Ptz = new SimulatedPtz { RefusesPresetWrites = true } };

    /// <summary>A PTZ with a fixed home position: Go home works (to the middle), Set home is refused, and the node says so.</summary>
    public static SimulatedCamera PtzFixedHome { get; } = Cam1 with { Name = "Sim ptz fixed home", Model = "H264 PTZ FixedHome", Ptz = new SimulatedPtz { FixedHome = true } };

    /// <summary>A PTZ whose node says it has no home position and refuses both home calls. It also reports no position, so Bullseye cannot keep a home for it either (spec rule 5): nothing home is offered.</summary>
    public static SimulatedCamera PtzNoHome { get; } = Cam1 with { Name = "Sim ptz no home", Model = "H264 PTZ NoHome", Ptz = new SimulatedPtz { HomeClaimed = false, ReportsPosition = false, SupportsAbsolute = false, FovTranslation = false } };

    /// <summary>The PTZ cameras, by port: <see cref="PtzFirstPort"/> and the six after it.</summary>
    public static IReadOnlyDictionary<int, SimulatedCamera> PtzByPort { get; } = new Dictionary<int, SimulatedCamera>
    {
        [PtzFirstPort] = PtzFull,
        [PtzFirstPort + 1] = PtzFixedSlots,
        [PtzFirstPort + 2] = PtzBlind,
        [PtzFirstPort + 3] = PtzHomeLies,
        [PtzFirstPort + 4] = PtzReadOnly,
        [PtzFirstPort + 5] = PtzFixedHome,
        [PtzFirstPort + 6] = PtzNoHome,
    };

    /// <summary>The port of <see cref="EventsBoth"/>; the other event cameras follow it, one port each. They do not follow the first port.</summary>
    public const int EventsFirstPort = 8460;

    /// <summary>Cam1 with an Events service: PullPoint and Basic Notification, Profile T and Profile M topics, and a clock that is right.</summary>
    public static SimulatedCamera EventsBoth { get; } = Cam1 with { Name = "Sim events", Model = "H264 Events", HasEventsService = true };

    /// <summary>Cam1 with an Events service that has Basic Notification only: CreatePullPointSubscription is a fault.</summary>
    public static SimulatedCamera EventsBasicOnly { get; } = Cam1 with
    {
        Name = "Sim events basic only",
        Model = "H264 Events Basic",
        HasEventsService = true,
        HasPullPoint = false,
        HasAnalyticsEvents = false,
    };

    /// <summary>Cam1 with no Events service at all.</summary>
    public static SimulatedCamera EventsNone { get; } = Cam1 with { Name = "Sim events none", Model = "H264 No Events" };

    /// <summary>Cam1 with PullPoint only, a clock 12 s ahead of real time, and a time zone that takes a fixed offset and no rule.</summary>
    public static SimulatedCamera EventsDrifting { get; } = Cam1 with
    {
        Name = "Sim events drifting",
        Model = "H264 Events Drift",
        HasEventsService = true,
        HasBasicNotification = false,
        HasAnalyticsEvents = false,
        ClockOffset = TimeSpan.FromSeconds(12),
        ZoneRules = ZoneRuleSupport.FixedOffsetOnly,
    };

    /// <summary>
    /// Cam1 with PullPoint only, shaped like some Hikvision cameras: it holds an empty pull for 25 s whatever it was asked,
    /// says motion on two topics, sends an Initialized burst (status properties too) with every new subscription, and ends a subscription
    /// that is not renewed by its termination time, as they all do.
    /// </summary>
    public static SimulatedCamera EventsHeldPulls { get; } = Cam1 with
    {
        Name = "Sim events held pulls",
        Model = "H264 Events Hold",
        HasEventsService = true,
        HasBasicNotification = false,
        HasAnalyticsEvents = false,
        HoldEmptyPull = TimeSpan.FromSeconds(25),
        MotionAlarmToo = true,
        StatusProperties = true,
        InitializedOnSubscribe = true,
    };

    /// <summary>The event cameras, by port: <see cref="EventsFirstPort"/> and the four after it.</summary>
    public static IReadOnlyDictionary<int, SimulatedCamera> EventsByPort { get; } = new Dictionary<int, SimulatedCamera>
    {
        [EventsFirstPort] = EventsBoth,
        [EventsFirstPort + 1] = EventsBasicOnly,
        [EventsFirstPort + 2] = EventsNone,
        [EventsFirstPort + 3] = EventsDrifting,
        [EventsFirstPort + 4] = EventsHeldPulls,
    };

    /// <summary>The port of <see cref="PtzSlowHttps"/>. It does not follow the PTZ cameras' ports.</summary>
    public const int PtzSlowHttpsPort = 8448;

    /// <summary>The port of <see cref="PtzWrongAddress"/>. It does not follow the PTZ cameras' ports.</summary>
    public const int PtzWrongAddressPort = 8449;

    /// <summary>A PTZ camera over HTTPS that takes a second and a half over every request, as a Dahua can: opening a session to it takes longer than one move is allowed.</summary>
    public static SimulatedCamera PtzSlowHttps { get; } = Cam1 with
    {
        Name = "Sim ptz slow https",
        Model = "H264 PTZ Slow",
        Ptz = new SimulatedPtz(),
        AnswerDelay = TimeSpan.FromMilliseconds(1500),
    };

    /// <summary>A PTZ camera over HTTPS that names its PTZ service on plain HTTP, port 80, as Dahua does: the box has to use the pinned HTTPS address instead.</summary>
    public static SimulatedCamera PtzWrongAddress { get; } = Cam1 with
    {
        Name = "Sim ptz wrong address",
        Model = "H264 PTZ Address",
        Ptz = new SimulatedPtz(),
        PtzAdvertisedOnPlainHttp = true,
    };

    /// <summary>The port of <see cref="PtzRelativeOnly"/>. It does not follow the PTZ cameras' ports.</summary>
    public const int PtzRelativeOnlyPort = 8450;

    /// <summary>The port of <see cref="PtzSwapped"/>. It does not follow the PTZ cameras' ports.</summary>
    public const int PtzSwappedPort = 8451;

    /// <summary>A PTZ camera that only takes steps: no continuous move (the node lists none and ContinuousMove is refused), RelativeMove, AbsoluteMove and presets work.</summary>
    public static SimulatedCamera PtzRelativeOnly { get; } = Cam1 with { Name = "Sim ptz relative only", Model = "H264 PTZ Steps", Ptz = new SimulatedPtz { RelativeOnly = true } };

    /// <summary>A cheap camera whose controls go the wrong way: its pan and tilt are crossed, and what it is told for up it does downwards.</summary>
    public static SimulatedCamera PtzSwapped { get; } = Cam1 with { Name = "Sim ptz swapped", Model = "H264 PTZ Swapped", Ptz = new SimulatedPtz { SwapsAxes = true, InvertsTilt = true } };

    /// <summary>
    /// A camera whose default space has pan and tilt the other way round (PTZ round 2, the Dahua whose first move went up): a request that names no space goes
    /// the wrong way, one that names it goes the right way. No field-of-view space, so a step is a generic relative move. In-process only: no port.
    /// </summary>
    public static SimulatedCamera PtzDefaultCrossed { get; } = Cam1 with { Name = "Sim ptz default crossed", Model = "H264 PTZ DefaultCrossed", Ptz = new SimulatedPtz { DefaultSpaceSwapsAxes = true, FovTranslation = false } };

    /// <summary>A camera that refuses a move whose timeout is not whole seconds, as a tested camera seems to: a held button works, a shorter move does not. In-process only: no port.</summary>
    public static SimulatedCamera PtzWholeSecondTimeouts { get; } = Cam1 with { Name = "Sim ptz whole second timeouts", Model = "H264 PTZ WholeSeconds", Ptz = new SimulatedPtz { WholeSecondTimeoutsOnly = true } };

    /// <summary>A camera that answers every ContinuousMove as taken and does not turn (a tested camera with a generic pulse). In-process only: no port.</summary>
    public static SimulatedCamera PtzIgnoresContinuous { get; } = Cam1 with { Name = "Sim ptz ignores continuous", Model = "H264 PTZ IgnoresContinuous", Ptz = new SimulatedPtz { IgnoresContinuousMoves = true } };

    /// <summary>A camera that moves on one axis at a time: a diagonal ContinuousMove is taken and does nothing (a tested camera). In-process only: no port.</summary>
    public static SimulatedCamera PtzNoDiagonal { get; } = Cam1 with { Name = "Sim ptz no diagonal", Model = "H264 PTZ NoDiagonal", Ptz = new SimulatedPtz { NoDiagonalMoves = true } };

    /// <summary>A camera that takes a move at once and answers it two seconds later (PTZ round 2, the latency spikes). In-process only: no port.</summary>
    public static SimulatedCamera PtzSlowMoves { get; } = Cam1 with { Name = "Sim ptz slow moves", Model = "H264 PTZ SlowMoves", Ptz = new SimulatedPtz { MoveReplyDelay = TimeSpan.FromSeconds(2) } };

    /// <summary>A camera whose field-of-view space is ±1, not ±100. In-process only: no port.</summary>
    public static SimulatedCamera PtzSmallFov { get; } = Cam1 with { Name = "Sim ptz small fov", Model = "H264 PTZ SmallFov", Ptz = new SimulatedPtz { FovRange = 1 } };

    /// <summary>The port of <see cref="Wide"/>. It does not follow the first port.</summary>
    public const int WidePort = 8447;

    /// <summary>A Hikvision-shaped pair: a 16:9 main of 2560×1440 and a 4:3 sub of 640×480, H.264, 15 fps.</summary>
    public static SimulatedCamera Wide { get; } = new("Sim wide", "CameraSim", "H264 Wide", User, Secret,
    [
        new SimulatedProfile("main", "Main stream", "H264", 2560, 1440, 15, "wide/main"),
        new SimulatedProfile("sub", "Sub stream", "H264", 640, 480, 15, "wide/sub"),
    ]);

    /// <summary>The port of <see cref="Talk"/>. It does not follow the first port.</summary>
    public const int TalkPort = 8465;

    /// <summary>The port of <see cref="DahuaTalk"/>. It does not follow the first port.</summary>
    public const int DahuaTalkPort = 8466;

    /// <summary>The RTSP port of <see cref="BackchannelResponder"/>, which <see cref="Talk"/>'s stream addresses name.</summary>
    public const int BackchannelPort = 8467;

    /// <summary>
    /// Cam1 with a speaker and an ONVIF audio backchannel (Phase 1e, talk): its stream addresses name the simulator's
    /// <see cref="BackchannelResponder"/>, which answers a DESCRIBE that asks for the backchannel with a <c>sendonly</c> PCMA track, and
    /// passes any other session on to the RTSP server, so the streams record as cam1's do.
    /// </summary>
    public static SimulatedCamera Talk { get; } = Cam1 with { Name = "Sim talk", Model = "H264 Talk", AudioOutputs = 1, TalkVariant = "talk" };

    /// <summary>
    /// A Dahua-shaped camera with a speaker and no backchannel (Phase 1e, talk): ONVIF over plain HTTP, cam1's streams, one audio output,
    /// and on its own port the maker's HTTP audio API (<see cref="HttpTalkResponder"/>): <c>devAudioOutput.cgi?action=getCollect</c> answers
    /// <c>result=1</c>, and <c>audio.cgi?action=postAudio</c> takes G.711 A-law.
    /// </summary>
    public static SimulatedCamera DahuaTalk { get; } = new("Sim dahua talk", "Dahua", "DH-IPC-SIM-TALK", User, Secret,
    [
        new SimulatedProfile("MediaProfile00000", "MediaProfile_Channel1_MainStream", "H264", 1280, 720, 25, "cam1/main"),
        new SimulatedProfile("MediaProfile00001", "MediaProfile_Channel1_SubStream1", "H264", 640, 360, 25, "cam1/sub"),
    ])
    {
        Audio = SimulatedAudio.Cam1 with
        {
            Initial = new Dictionary<string, SimulatedAudioSetting>(StringComparer.Ordinal) { ["MediaProfile00000"] = new("G711", 8, 64) },
            Paths = new Dictionary<string, string>(StringComparer.Ordinal),
        },
        AudioOutputs = 1,
        TalkVariant = "dahua-talk",
    };

    /// <summary>The talk cameras, by variant name: what the control host's talk profiles name as their simulator, and the backchannel one.</summary>
    public static IReadOnlyDictionary<string, SimulatedCamera> TalkVariants { get; } = new Dictionary<string, SimulatedCamera>(StringComparer.Ordinal)
    {
        ["talk"] = Talk,
        ["dahua-talk"] = DahuaTalk,
    };

    /// <summary>Which camera answers on which port of the simulator.</summary>
    public static IReadOnlyDictionary<int, SimulatedCamera> ByPort { get; } = new Dictionary<int, SimulatedCamera>
    {
        [FirstPort] = Cam1,
        [8582] = Cam2,
        [8583] = Secure,
        [8584] = NoName,
        [8585] = Open,
        [8586] = Elsewhere,
        [8587] = Slow,
        [8588] = Silent,
        [8589] = Gop15,
        [8590] = Deaf15,
    };
}
