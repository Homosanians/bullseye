using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// The fault codes the probe prints. A fault code is text the camera chose, and a code
/// that only looks plain can carry an address or a secret (<c>ip-192-0-2-10</c>,
/// <c>C000020A</c>, a host name in capitals). So the probe prints a code only when it
/// knows it, and then prints its own spelling of the name, none of the camera's letters:
/// the camera's prefix is not printed either.
/// </summary>
public static partial class FaultCodes
{
    /// <summary>
    /// The names of the fault codes of SOAP 1.2 and of the ONVIF core and media
    /// specifications, without their namespace prefix. Matched exactly, case included.
    /// </summary>
    private static readonly FrozenSet<string> Known = FrozenSet.ToFrozenSet(
        [
            // SOAP 1.2 fault codes.
            "VersionMismatch", "MustUnderstand", "DataEncodingUnknown", "Sender", "Receiver",

            // ONVIF core: subcodes of Sender.
            "WellFormed", "TagMismatch", "Tag", "Namespace", "MissingAttr", "ProhibAttr", "InvalidArgs", "InvalidArgVal",
            "UnknownAction", "OperationProhibited", "NotAuthorized",

            // ONVIF core: subcodes of Receiver.
            "ActionNotSupported", "Action", "OutofMemory", "CriticalError",

            // ONVIF media: what a request about profiles and streams is refused with.
            "NoProfile", "NoConfig", "NoSource", "ConfigModify", "ConfigurationConflict", "ProfileExists", "MaxNVTProfiles",
            "DeletionOfFixedProfile", "IncompleteConfiguration", "InvalidStreamSetup", "StreamConflict",
        ],
        StringComparer.Ordinal);

    /// <summary>
    /// The name to print for a fault code, or null when the code is not shown: when it is
    /// not <c>prefix:Name</c> with a short prefix of letters and digits and a known name.
    /// </summary>
    public static string? NameToPrint(string? code) =>
        code is not null && PrefixedName().Match(code) is { Success: true } match && Known.TryGetValue(match.Groups["name"].Value, out string? name)
            ? name
            : null;

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]{0,7}:(?<name>[A-Za-z]{1,32})$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex PrefixedName();
}
