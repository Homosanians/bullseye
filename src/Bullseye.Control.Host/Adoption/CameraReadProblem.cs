using System.Globalization;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Onvif;
using Bullseye.Diagnostics;

namespace Bullseye.Control.Host.Adoption;

/// <summary>
/// What the person is told, and what the log says, when a camera answered ONVIF and still could not
/// be read. Each kind of failure has its own words; the codec text appears only when the codec is the
/// reason. Nothing here quotes an address, a login, a host or the camera's reply: a check is named,
/// an address is shown only as <see cref="StreamAddressShape"/> shapes it.
/// </summary>
public sealed record CameraReadProblem(string Type, string Title, string Detail, IReadOnlyList<SkippedProfile> Profiles)
{
    /// <summary>The words for a camera whose login cannot be taken out of its stream addresses.</summary>
    public const string LoginInAddressDetail = "The camera puts its login into its stream addresses in a form Bullseye cannot take out; \"Details\" shows which check failed. Add the camera with \"Camera without ONVIF\" instead: a stream link with the login before the host (rtsp://user:password@host/...), in its query or in its path (user=...&password=...) is taken.";

    /// <summary>The words of the problem for a failed read that is not a login, a certificate, the network or a silence.</summary>
    public static CameraReadProblem Describe(OnvifException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        IReadOnlyList<SkippedProfile> profiles = error.Skipped;
        switch (error.Failure)
        {
            case OnvifFailure.NoUsableStream:
            case OnvifFailure.StreamAddressHoldsLogin when profiles.Count > 0:
                return NoStream(error, profiles);
            case OnvifFailure.StreamAddressHoldsLogin:
                return new CameraReadProblem(Problems.CameraLoginInAddress, "The camera puts its login in the stream address", LoginInAddressDetail, profiles);
            case OnvifFailure.Fault:
                return new CameraReadProblem(
                    Problems.CameraUnreachable,
                    "The camera refused a request",
                    $"The camera answered an ONVIF request with a fault ({StreamAddressShape.Code(error.FaultCode)}), and the login was not the reason. The log has the details; the camera's firmware may not support what the server asks.",
                    profiles);
            case OnvifFailure.HttpStatus:
                return new CameraReadProblem(
                    Problems.CameraUnreachable,
                    "The camera answered with an error",
                    $"The camera's ONVIF service answered HTTP {(error.HttpStatus ?? 0).ToString(CultureInfo.InvariantCulture)}. Check that this is the camera's ONVIF port, and that ONVIF is switched on in its settings.",
                    profiles);
            case OnvifFailure.UnreadableReply:
                return new CameraReadProblem(
                    Problems.CameraUnreachable,
                    "The camera's answer is not ONVIF",
                    "Something answered, but its reply was not the XML an ONVIF camera sends. Check that this is the camera's ONVIF port, not its web page.",
                    profiles);
            default:
                return new CameraReadProblem(
                    Problems.CameraUnreachable,
                    "The camera could not be read",
                    "It answered ONVIF, but its answer was not what the server expected. The server's log names the check that failed.",
                    profiles);
        }
    }

    /// <summary>Logs a failed read: the check that failed, the exception type and the fault code, and never the camera's reply.</summary>
    public static void Log(ILogger logger, OnvifException error)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(error);
        string check = error.Check ?? "none named";
        if (error.Skipped.Count > 0)
        {
            check += "; " + string.Join("; ", error.Skipped.Select(skipped => skipped.Detail));
        }

        string type = error.InnerException is null ? error.GetType().Name : $"{error.GetType().Name} caused by {error.InnerException.GetType().Name}";
        string fault = error.FaultCode is null ? "none" : StreamAddressShape.Code(error.FaultCode);
        string status = error.HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "none";
        ControlLog.CameraNotReadBecause(logger, error.Failure, type, fault, status, check);
    }

    private static CameraReadProblem NoStream(OnvifException error, IReadOnlyList<SkippedProfile> profiles)
    {
        if (profiles.Count > 0 && profiles.All(skipped => skipped.Reason == ProfileSkip.LoginInAddress))
        {
            return new CameraReadProblem(Problems.CameraLoginInAddress, "The camera puts its login in the stream address", LoginInAddressDetail, profiles);
        }

        if (profiles.Count > 0 && profiles.All(skipped => skipped.Reason == ProfileSkip.RtspsNotSupported))
        {
            return new CameraReadProblem(Problems.CameraNoStream, "The camera gives only RTSPS streams", StreamLinks.RtspsRefusal, profiles);
        }

        if (profiles.Count == 0)
        {
            const string Media2Words = "The camera also has a newer ONVIF media service (Media2), which may list its streams, but this version of Bullseye does not read it. Add the camera by its stream addresses.";
            if (error.ProfilesRefused)
            {
                return new CameraReadProblem(
                    Problems.CameraNoStream,
                    "The camera would not list its streams",
                    error.Media2Offered
                        ? "It refused the request for its streams (GetProfiles) in its first ONVIF media service. " + Media2Words
                        : "It refused the request for its streams (GetProfiles). The log has the answer's code. Add the camera by its stream addresses.",
                    profiles);
            }

            return new CameraReadProblem(
                Problems.CameraNoStream,
                "The camera lists no streams",
                error.Media2Offered
                    ? "Its first ONVIF media service lists no video profile. " + Media2Words
                    : "It answered, but its media service lists no video profile. Check that a video stream is switched on in the camera's settings, or add the camera by its stream addresses.",
                profiles);
        }

        if (profiles.All(skipped => skipped.Reason == ProfileSkip.NotRecordableCodec))
        {
            return new CameraReadProblem(
                Problems.CameraNoStream,
                "The camera has no H.264 or H.265 stream",
                error.Media2Offered
                    ? "None of the streams it lists is H.264 or H.265, the only video this server records. The camera also has a newer ONVIF media service (Media2), which may list more, but this version of Bullseye does not read it. Change the video format of a stream in the camera's settings, or add the camera by its stream addresses."
                    : "None of the streams it lists is H.264 or H.265, the only video this server records. Change the video format of a stream in the camera's settings, or add the camera by its stream addresses.",
                profiles);
        }

        if (profiles.All(skipped => skipped.Reason is ProfileSkip.StreamUriRefused or ProfileSkip.StreamUriUnreadable or ProfileSkip.NotRecordableCodec))
        {
            return new CameraReadProblem(
                Problems.CameraNoStream,
                "The camera would not give a stream address",
                "It lists its streams, but refused or garbled the request for their addresses (GetStreamUri). \"Details\" shows what each stream answered. Add the camera by its stream addresses.",
                profiles);
        }

        return new CameraReadProblem(
            Problems.CameraNoStream,
            "None of the camera's streams could be used",
            "Each of its streams was left out for its own reason; \"Details\" lists them. Add the camera by its stream addresses if you know them.",
            profiles);
    }
}
