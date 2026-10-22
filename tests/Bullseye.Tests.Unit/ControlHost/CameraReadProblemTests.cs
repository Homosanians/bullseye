using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Onvif;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Each way a read of a camera can fail has its own words, and the codec is named only when the codec is the reason.</summary>
public class CameraReadProblemTests
{
    private const string CodecWords = "H.264 or H.265";

    private static SkippedProfile Skip(ProfileSkip reason) => new("p0", reason, $"profile p0 {reason}");

    private static OnvifException NoStream(bool media2, params ProfileSkip[] reasons) => new("none usable")
    {
        Failure = OnvifFailure.NoUsableStream,
        Skipped = [.. reasons.Select(Skip)],
        Media2Offered = media2,
    };

    [Fact]
    public void A_codec_that_is_not_recordable_says_so()
    {
        CameraReadProblem problem = CameraReadProblem.Describe(NoStream(false, ProfileSkip.NotRecordableCodec));

        Assert.Equal(("urn:bullseye:problem:camera-no-stream", "The camera has no H.264 or H.265 stream"), (problem.Type, problem.Title));
        Assert.DoesNotContain("Media2", problem.Detail, StringComparison.Ordinal);
        Assert.Single(problem.Profiles);
    }

    [Fact]
    public void A_camera_with_a_second_media_service_that_this_version_does_not_read_says_so()
    {
        CameraReadProblem problem = CameraReadProblem.Describe(NoStream(true, ProfileSkip.NotRecordableCodec, ProfileSkip.NotRecordableCodec));

        Assert.Contains("Media2", problem.Detail, StringComparison.Ordinal);
        Assert.Contains("does not read it", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_camera_that_lists_nothing_says_that()
    {
        CameraReadProblem problem = CameraReadProblem.Describe(NoStream(false));

        Assert.Equal("The camera lists no streams", problem.Title);
        Assert.DoesNotContain(CodecWords, problem.Title + problem.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ProfileSkip.StreamUriRefused)]
    [InlineData(ProfileSkip.StreamUriUnreadable)]
    public void A_camera_that_would_not_give_a_stream_address_says_that_without_naming_the_codec(ProfileSkip reason)
    {
        CameraReadProblem problem = CameraReadProblem.Describe(NoStream(false, reason, ProfileSkip.NotRecordableCodec));

        Assert.Equal("The camera would not give a stream address", problem.Title);
        Assert.DoesNotContain(CodecWords, problem.Title + problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_login_in_every_address_is_the_login_in_address_problem_with_the_profiles()
    {
        CameraReadProblem problem = CameraReadProblem.Describe(NoStream(false, ProfileSkip.LoginInAddress, ProfileSkip.LoginInAddress));

        Assert.Equal(("urn:bullseye:problem:camera-login-in-address", CameraReadProblem.LoginInAddressDetail), (problem.Type, problem.Detail));
        Assert.Equal(2, problem.Profiles.Count);
        Assert.DoesNotContain(CodecWords, problem.Title + problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Profiles_left_out_for_different_reasons_say_that_and_point_to_the_details()
    {
        CameraReadProblem problem = CameraReadProblem.Describe(NoStream(false, ProfileSkip.LoginInAddress, ProfileSkip.NotRecordableCodec, ProfileSkip.NotRtsp));

        Assert.Equal("None of the camera's streams could be used", problem.Title);
        Assert.Contains("Details", problem.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(CodecWords, problem.Title + problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_login_that_cannot_be_taken_out_without_any_profile_is_the_login_in_address_problem()
    {
        CameraReadProblem problem = CameraReadProblem.Describe(new OnvifException("x") { Failure = OnvifFailure.StreamAddressHoldsLogin });

        Assert.Equal("urn:bullseye:problem:camera-login-in-address", problem.Type);
    }

    [Theory]
    [InlineData(OnvifFailure.Fault, "The camera refused a request", "ter:InvalidArgVal")]
    [InlineData(OnvifFailure.HttpStatus, "The camera answered with an error", "HTTP 500")]
    [InlineData(OnvifFailure.UnreadableReply, "The camera's answer is not ONVIF", "not the XML")]
    [InlineData(OnvifFailure.Other, "The camera could not be read", "log names the check")]
    public void Each_other_failure_has_its_own_title_and_none_names_the_codec(OnvifFailure failure, string title, string detailHas)
    {
        CameraReadProblem problem = CameraReadProblem.Describe(new OnvifException("x") { Failure = failure, FaultCode = "ter:InvalidArgVal", HttpStatus = 500 });

        Assert.Equal(("urn:bullseye:problem:camera-unreachable", title), (problem.Type, title));
        Assert.Equal(title, problem.Title);
        Assert.Contains(detailHas, problem.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(CodecWords, problem.Title + problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fault_code_with_markup_in_it_is_cut_down_before_it_is_shown()
    {
        CameraReadProblem problem = CameraReadProblem.Describe(new OnvifException("x") { Failure = OnvifFailure.Fault, FaultCode = "ter:Bad<script>alert(1)</script> https://192.0.2.7/x" });

        Assert.DoesNotContain("<", problem.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.7", problem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void The_log_names_the_failure_the_exception_type_the_fault_code_and_the_check_and_nothing_the_camera_wrote_beyond_the_code()
    {
        var lines = new List<string>();
        var error = new OnvifException("The camera's reply: secret-reply-text 192.0.2.7")
        {
            Failure = OnvifFailure.Fault,
            FaultCode = "ter:ActionNotSupported",
            FaultText = "secret-reply-text",
            HttpStatus = 400,
            Check = "GetStreamUri of profile p0 answered Fault ter:ActionNotSupported",
        };

        CameraReadProblem.Log(new ListLogger(lines), error);

        string line = Assert.Single(lines);
        Assert.Contains("Fault", line, StringComparison.Ordinal);
        Assert.Contains("OnvifException", line, StringComparison.Ordinal);
        Assert.Contains("ter:ActionNotSupported", line, StringComparison.Ordinal);
        Assert.Contains("HTTP 400", line, StringComparison.Ordinal);
        Assert.Contains("GetStreamUri of profile p0", line, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-reply-text", line, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.7", line, StringComparison.Ordinal);
    }

    private sealed class ListLogger(List<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(formatter(state, exception));
    }
}
