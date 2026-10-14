using Microsoft.Extensions.Logging;

namespace Bullseye.Contracts.Media;

/// <summary>
/// The one way a message of the contract that holds a camera login gets into a log: as a few
/// numbers taken out of it. The messages print everything they hold, logins included, so no log
/// method anywhere takes one (a test holds that for every project), and a host that wants to say
/// what it sent or received calls these. Nothing here reads a user name, a password or an address.
/// </summary>
/// <remarks>
/// The control plane calls <see cref="Configuration"/> before every push (<c>MediaLink</c>); the media core is to call both.
/// The media core calls <see cref="Configuration"/> where it is handed a configuration to apply
/// and <see cref="Preview"/> where a preview is asked for (<c>MediaControl</c> in
/// <c>Bullseye.Media.Host</c>, Task 23 of the Phase 1 plan); the control plane calls
/// <see cref="Configuration"/> where it pushes one (<c>MediaLink</c> in
/// <c>Bullseye.Control.Host</c>, Task 25). Each adds its own line beside it to say what it did.
/// Should both end up logging the values themselves, this class goes, and with it the mention
/// of it in the header of <c>media_core.proto</c>; the tests that keep messages out of logs do
/// not depend on it.
/// </remarks>
public static partial class ContractLog
{
    /// <summary>Says which configuration this is and how much is in it. The caller's own line says what it does with it.</summary>
    public static void Configuration(ILogger logger, DesiredConfiguration desired)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(desired);
        if (!logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        int streams = 0;
        int logins = 0;
        foreach (CameraSettings camera in desired.Cameras)
        {
            streams += camera.Streams.Count;
            logins += camera.UserName.Length > 0 ? 1 : 0;
        }

        int revision = ContractRevision.Of(desired);
        Configuration(logger, desired.Version, revision, desired.Cameras.Count, streams, logins, desired.KeptCameras.Count, desired.SegmentSeconds);
    }

    /// <summary>Says which preview this is and how much is asked of it.</summary>
    public static void Preview(ILogger logger, PreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(request);
        if (!logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        Preview(logger, request.PreviewId, request.Streams.Count, request.UserName.Length > 0, request.WaitSeconds, request.LifetimeSeconds);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Configuration version {Version} (contract revision {Revision}): {Cameras} camera(s), {Streams} stream(s), {Logins} camera(s) with a login, {Kept} camera(s) kept as they run, segments of {SegmentSeconds} s")]
    private static partial void Configuration(ILogger logger, long version, int revision, int cameras, int streams, int logins, int kept, int segmentSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preview {Preview}: {Streams} stream(s), with a login: {HasLogin}, waits {WaitSeconds} s, lives {LifetimeSeconds} s")]
    private static partial void Preview(ILogger logger, string preview, int streams, bool hasLogin, int waitSeconds, int lifetimeSeconds);
}
