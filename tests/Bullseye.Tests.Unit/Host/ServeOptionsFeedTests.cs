using Bullseye.Media.Host;

namespace Bullseye.Tests.Unit.Host;

/// <summary>The analysis feed's settings of serve mode, as the environment gives them (Phase 1d Task 7).</summary>
public class ServeOptionsFeedTests
{
    private static ServeOptions From(params (string Name, string Value)[] set) =>
        ServeOptions.FromEnvironment(name => set.FirstOrDefault(pair => pair.Name == name).Value);

    [Fact]
    public void Unset_the_feed_socket_is_under_the_data_directory_on_linux_only_and_the_ai_pid_file_is_the_supervisors()
    {
        ServeOptions options = From(("BULLSEYE_DATA", "/srv/box"));

        Assert.Equal(OperatingSystem.IsLinux() ? Path.Combine("/srv/box", "run", "media-feed.sock") : null, options.FeedSocket);
        Assert.Equal("/tmp/bullseye-ai.pid", options.AiPidFile);
    }

    [Fact]
    public void A_set_feed_socket_and_ai_pid_file_are_used_as_they_are()
    {
        ServeOptions options = From(("BULLSEYE_MEDIA_FEED_SOCKET", "/run/x/f.sock"), ("BULLSEYE_MEDIA_AI_PID_FILE", "/state/ai.pid"));

        Assert.Equal("/run/x/f.sock", options.FeedSocket);
        Assert.Equal("/state/ai.pid", options.AiPidFile);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("OFF")]
    public void Off_listens_on_no_feed_socket(string value)
    {
        Assert.Null(From(("BULLSEYE_MEDIA_FEED_SOCKET", value)).FeedSocket);
    }
}
