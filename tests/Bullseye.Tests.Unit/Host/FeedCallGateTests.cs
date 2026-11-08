using System.Net;
using System.Security.Cryptography;
using Bullseye.Media.Host;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Http;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// Who may call what (D21), decided on the request alone, on any platform: the serve tests check the same over a real Unix
/// socket where one can be had. Recorded reads (Phase 1f D4) are the AI host's, beside the feed, on the feed's socket only.
/// </summary>
public sealed class FeedCallGateTests : IDisposable
{
    private const string Status = "/bullseye.media.v1.MediaCoreControl/GetStatus";

    private readonly TempDirectory _keys = new();
    private readonly AiTokenCheck _ai;
    private readonly string _token;

    public FeedCallGateTests()
    {
        byte[] key = RandomNumberGenerator.GetBytes(AiIdentity.KeyLength);
        File.WriteAllBytes(Path.Combine(_keys.Path, AiIdentity.FileName), key);
        _token = Convert.ToBase64String(key);
        _ai = new AiTokenCheck(_keys.Path, new ManualTimeProvider(new DateTimeOffset(2026, 11, 8, 8, 0, 0, TimeSpan.Zero)), new FeedHealth(), new RecordedLog());
        _ai.LookNow();
    }

    public void Dispose() => _keys.Dispose();

    [Theory]
    [InlineData(FeedCallGate.FeedPath)]
    [InlineData(FeedCallGate.RecordedPath)]
    public void On_the_feed_socket_the_ai_host_may_open_the_feed_and_read_recordings(string path)
    {
        Assert.Null(FeedCallGate.Refusal(Request(path, onSocket: true, _token), _ai));
        Assert.Equal(StatusCodes.Status401Unauthorized, FeedCallGate.Refusal(Request(path, onSocket: true, token: null), _ai)?.Status);
    }

    [Fact]
    public void On_the_feed_socket_the_ai_host_may_call_nothing_else()
    {
        Assert.Equal(StatusCodes.Status403Forbidden, FeedCallGate.Refusal(Request(Status, onSocket: true, _token), _ai)?.Status);
    }

    [Theory]
    [InlineData(FeedCallGate.FeedPath)]
    [InlineData(FeedCallGate.RecordedPath)]
    public void On_the_control_endpoint_the_feed_and_recorded_reads_are_refused_to_everyone(string path)
    {
        Assert.Equal(StatusCodes.Status403Forbidden, FeedCallGate.Refusal(Request(path, onSocket: false, _token), _ai)?.Status);
        Assert.Equal(StatusCodes.Status403Forbidden, FeedCallGate.Refusal(Request(path, onSocket: false, token: null), _ai)?.Status);
        Assert.Null(FeedCallGate.Refusal(Request(Status, onSocket: false, token: null), _ai));
    }

    private static DefaultHttpContext Request(string path, bool onSocket, string? token)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Connection.LocalIpAddress = onSocket ? null : IPAddress.Loopback;
        if (token is not null)
        {
            context.Request.Headers.Authorization = "Bearer " + token;
        }

        return context;
    }
}
