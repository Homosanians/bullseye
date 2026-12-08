namespace Bullseye.Diagnostics.Redaction;

/// <summary>What happens to a field: it passes, it becomes its kind's token, or it is unknown and hidden as text.</summary>
internal enum FieldRuleKind
{
    Pass,
    Kind,
    Unknown,
}

/// <summary>The rule for one field key; <see cref="Kind"/> is set for <see cref="FieldRuleKind.Kind"/> only.</summary>
internal readonly record struct FieldRule(FieldRuleKind Rule, SensitiveKind? Kind);

/// <summary>
/// The rule for every log property and JSON field by its key. The list is an allowlist built from the placeholders of the
/// log messages and scopes in <c>src/</c>: a key not listed here is unknown and its string value is hidden as text, so a
/// new placeholder is hidden until someone decides it is safe. Keys are matched in any letter case.
/// </summary>
internal static class FieldRules
{
    private static readonly FieldRule PassRule = new(FieldRuleKind.Pass, null);
    private static readonly FieldRule UnknownRule = new(FieldRuleKind.Unknown, null);

    private static readonly Dictionary<string, FieldRule> Rules = Build();

    /// <summary>Endings of keys that hold a number, a duration, a size, a flag or an id that names nothing.</summary>
    private static readonly string[] PassEndings =
    [
        "Seconds", "Milliseconds", "Ms", "Minutes", "Hours", "Days", "Bytes", "Megabytes", "MiB", "Percent", "Count", "Port",
        "Frames", "Steps", "Length", "Id", "Idc", "Rate", "Columns",
    ];

    /// <summary>Starts of keys that hold a flag or a limit.</summary>
    private static readonly string[] PassStarts = ["Has", "Can", "Is", "Max", "Min"];

    /// <summary>The rule for <paramref name="key"/>.</summary>
    public static FieldRule Classify(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (Rules.TryGetValue(key, out FieldRule rule))
        {
            return rule;
        }

        // Endings and starts are matched in the key's own case so that "Paid" is not an id and "Island" no flag.
        bool pass = PassEndings.Any(ending => key.Length > ending.Length && key.EndsWith(ending, StringComparison.Ordinal))
            || PassStarts.Any(start => key.Length > start.Length && key.StartsWith(start, StringComparison.Ordinal) && char.IsUpper(key[start.Length]));
        return pass ? PassRule : UnknownRule;
    }

    /// <summary>Whether <paramref name="key"/> is in the list itself, not only matched by an ending or a start.</summary>
    public static bool IsListed(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Rules.ContainsKey(key);
    }

    /// <summary>A key whose value is a version or revision number (<c>Version</c>, <c>ProductVersion</c>), whose dotted quad is no address.</summary>
    public static bool IsVersion(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.EndsWith("Version", StringComparison.OrdinalIgnoreCase) || key.EndsWith("Revision", StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, FieldRule> Build()
    {
        var rules = new Dictionary<string, FieldRule>(StringComparer.OrdinalIgnoreCase);

        void Kind(SensitiveKind kind, params string[] keys)
        {
            foreach (string key in keys)
            {
                rules.Add(key, new FieldRule(FieldRuleKind.Kind, kind));
            }
        }

        void Pass(params string[] keys)
        {
            foreach (string key in keys)
            {
                rules.Add(key, PassRule);
            }
        }

        // Cameras by name or id, also in a logging scope; "Device" is the inference device (CPU, GPU), not a camera.
        Kind(SensitiveKind.Camera, "Camera", "CameraId", "Cameras", "DeviceId", "CameraHold");
        // Zones.
        Kind(SensitiveKind.Zone, "Zone", "ZoneId", "Zones", "ZoneTakenAs");
        // People who sign in, and whoever acted.
        Kind(SensitiveKind.User, "User", "UserId", "UserName", "Users", "Admin", "AdminUser", "Login", "Logins", "Who", "ActorName", "StartedBy", "SeenBy");
        // Faces and people.
        Kind(SensitiveKind.Person, "Person", "PersonId", "Identity");
        // Plate texts.
        Kind(SensitiveKind.Plate, "Plate");
        // Serial numbers and MAC addresses.
        Kind(SensitiveKind.Serial, "Serial", "SerialNumber");
        Kind(SensitiveKind.Mac, "Mac", "MacAddress");
        // Emails.
        Kind(SensitiveKind.Email, "Email", "Mail");
        // URLs and addresses a request or a stream came from or goes to.
        Kind(SensitiveKind.Address, "Url", "Uri", "Address", "Source", "Origin", "Endpoint", "Authority", "Listen", "MediaCoreAddress", "AiAddress", "DeviceService", "IPAddress");
        // Host names and networks.
        Kind(SensitiveKind.Host, "Host", "Hosts", "Name", "Network", "TrustedProxies");
        // Files and directories, whose user names are hidden.
        Kind(SensitiveKind.Path, "Path", "File", "FileName", "Directory", "BasePath", "DataDirectory", "CgroupDirectory", "RecordingsDirectory", "KeyDirectory", "ListPath", "DefaultPath", "WebRoot", "VolumeRoot", "TlsKeyFile", "TlsCertificateFile", "CaFileName", "AiSocket", "AiPidFile", "Manifest");

        // Not here on purpose, so hidden as text: Change, Result and Outcome can quote what a camera answered, Trigger can be
        // a filter's name, Service a push server's address, Route a request path with typed search words.

        // Closed vocabularies: our own names for streams, states, reasons, codecs, levels, kinds, methods and outcomes.
        Pass("Stream", "Streams", "State", "Reason", "Codec", "Codecs", "VideoCodec", "AudioCodec", "Level", "Levels", "LogLevel", "Kind", "Method", "Status", "HttpStatus", "Code", "FaultCode", "ExitCode");
        Pass("Mode", "Role", "Scheme", "Stage", "Phase", "Step", "Verdict", "Action", "Direction", "Feature", "Family", "Klass", "FootageClass", "Label", "FromLabel", "Axis", "Side", "Form", "How", "Which", "Trust", "Clock", "Sink", "Log", "Field", "Restart", "KeepAliveMethod", "Command", "Variable");
        // Error and exception types are our code's names, not the user's.
        Pass("ErrorType", "ExceptionType", "ExceptionTypes");
        // Versions, revisions, modules, models and the inference device.
        Pass("Version", "ProductVersion", "Revision", "Database", "From", "To", "Tag", "Module", "Model", "Device", "Schema");
        // Times and counts written as text.
        Pass("Start", "End", "At", "NotAfter", "Expires", "NtpTime", "RtpTimestamp", "Age", "Window", "Total", "Amount", "Pan", "Tilt", "Zoom", "Dx", "Dy", "AimX", "AimY", "Width", "Height", "Fps", "Confidence");

        return rules;
    }
}
