namespace Bullseye.Control.Host.Audit;

/// <summary>
/// The names of what is audited, spelled as the API contract's <c>AUDIT_ACTIONS</c> spells them. A task that
/// audits something adds no name here: it uses one of these.
/// </summary>
public static class AuditActions
{
    public const string SignIn = "sign_in";
    public const string SignInRefused = "sign_in_refused";
    public const string SignOut = "sign_out";
    public const string PasswordChanged = "password_changed";
    public const string LiveViewed = "live_viewed";
    public const string PlaybackViewed = "playback_viewed";
    public const string CaseDownloaded = "case_downloaded";
    public const string ClipDownloaded = "clip_downloaded";
    public const string ShareCreated = "share_created";
    public const string ShareRevoked = "share_revoked";
    public const string ShareOpened = "share_opened";
    public const string ShareRefused = "share_refused";
    public const string UserCreated = "user_created";
    public const string UserChanged = "user_changed";
    public const string UserDeleted = "user_deleted";
    public const string InviteAccepted = "invite_accepted";
    public const string InviteSent = "invite_sent";
    public const string SettingsChanged = "settings_changed";
    public const string DeviceAdded = "device_added";
    public const string DeviceChanged = "device_changed";
    public const string DeviceDeleted = "device_deleted";
    public const string MediaReplaced = "media_replaced";
    public const string MailSettingsChanged = "mail_settings_changed";
    public const string AccessRefused = "access_refused";

    /// <summary>One talk session through a camera's speaker: who, which camera, how (backchannel or vendor API) and how many seconds.</summary>
    public const string TalkSession = "talk_session";

    /// <summary>A talk ticket refused: the user lacks Talk, or the camera is outside their scope.</summary>
    public const string TalkRefused = "talk_refused";

    /// <summary>An alert rule created, changed, switched on or off or deleted, or the rules put in another order.</summary>
    public const string AlertRuleChanged = "alert_rule_changed";

    /// <summary>The box armed or disarmed by hand, or its arming schedule changed. Armed was removed: nothing writes it any more; kept so old rows read and filter as before.</summary>
    public const string ArmedChanged = "armed_changed";

    /// <summary>The mode switched by hand (Home or Away), or a switch ended to go back to the schedule (spec 2026-11-23).</summary>
    public const string SwitchedMode = "switched_mode";

    /// <summary>A filter created, changed or deleted through the filters routes.</summary>
    public const string FilterChanged = "filter_changed";

    /// <summary>A subscription an admin set or removed for someone else.</summary>
    public const string SubscriptionChanged = "subscription_changed";

    /// <summary>A rule on a filter added, changed (its level, on or off, its end time) or removed.</summary>
    public const string FilterRuleChanged = "filter_rule_changed";

    /// <summary>A user changed how notices reach them: their delivery settings or a push device's name (their own e-mail address is <see cref="UserChanged"/>).</summary>
    public const string DeliveryChanged = "delivery_changed";

    /// <summary>A user sent themselves a test notice of one of their subscriptions (the Notifications tab's "Send a test").</summary>
    public const string NoticeTested = "notice_tested";

    /// <summary>An admin deleted a module's data from Settings › Modules: its rows in the shared tables and its own tables (its settings are kept).</summary>
    public const string ModuleDataDeleted = "module_data_deleted";

    /// <summary>
    /// A wide read grant issued (spec "Recorded reads by the AI host"): a <c>range</c> grant over one camera's hours or an <c>all</c> grant
    /// over every tier-2 camera, for a re-index. Who, what and when; the narrow <c>job</c> grants are counted, not logged.
    /// </summary>
    public const string ReadGrantIssued = "read_grant_issued";

    /// <summary>An admin made, renamed or deleted a module's list, or put an identity on it or took one off (1f Task 13).</summary>
    public const string ListChanged = "list_changed";

    /// <summary>An admin made, named, changed or deleted a module's identity (a known vehicle, 1f Task 13); its texts are never written out.</summary>
    public const string IdentityChanged = "identity_changed";

    /// <summary>A person's delete began (1h D11): written once, before anything of theirs goes; who, and whom.</summary>
    public const string IdentityDeleteStarted = "identity_delete_started";

    /// <summary>A person's delete finished (1h D11), by who asked or, after a stop, by the system at start; written once.</summary>
    public const string IdentityDeleted = "identity_deleted";

    /// <summary>A manager merged one person into another (1h Task 16b): written once, about the person kept; the one merged in is gone.</summary>
    public const string IdentityMerged = "identity_merged";

    /// <summary>An admin cancelled a re-index run (1f Task 15): what it had done stays, the rest of its work leaves the queue.</summary>
    public const string ReindexCancelled = "reindex_cancelled";

    /// <summary>
    /// An admin changed the model library (1d Task 18b): a download started or ended, an upload, a custom model added or
    /// confirmed, a model removed, a test on a picture. A file refused for its hash is audited too.
    /// </summary>
    public const string ModelChanged = "model_changed";

    /// <summary>A person started or stopped a PTZ camera's follow (1k autotrack): who, which camera, and what was followed.</summary>
    public const string PtzFollow = "ptz_follow";

    /// <summary>An admin deleted a deleted camera's footage from Settings, Storage: its recordings and event footage, but what open cases hold.</summary>
    public const string FootageDeleted = "footage_deleted";

    /// <summary>An admin asked the updater to install a release (release plumbing, Task 8): who, from which version to which, and the request's id.</summary>
    public const string UpdateRequested = "update_requested";

    /// <summary>An update automatic updates asked for ended: installed, rolled back or failed (Task 10), by the system: the versions and the request.</summary>
    public const string UpdateEnded = "update_ended";

    /// <summary>
    /// An admin forgot a module's static place (plates precision, Task 5): who, the camera and the module. Never a read's text: a place
    /// holds none.
    /// </summary>
    public const string StaticPlaceForgotten = "static_place_forgotten";

    /// <summary>Every name above, in the contract's order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        SignIn, SignInRefused, SignOut, PasswordChanged, LiveViewed, PlaybackViewed, CaseDownloaded, ClipDownloaded, ShareCreated,
        ShareRevoked, ShareOpened, ShareRefused, UserCreated, UserChanged, UserDeleted, InviteAccepted, InviteSent, SettingsChanged,
        DeviceAdded, DeviceChanged, DeviceDeleted, MediaReplaced, MailSettingsChanged, AccessRefused, TalkSession, TalkRefused,
        AlertRuleChanged, ArmedChanged, FilterChanged, SubscriptionChanged, FilterRuleChanged, DeliveryChanged, NoticeTested,
        ModuleDataDeleted, ReadGrantIssued, ListChanged, IdentityChanged, IdentityDeleteStarted, IdentityDeleted,
        IdentityMerged, ReindexCancelled, ModelChanged, PtzFollow,
        FootageDeleted, UpdateRequested, UpdateEnded, StaticPlaceForgotten,
    ];
}
