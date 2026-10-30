using System.Text;
using Bullseye.Control.Host.Talk;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The talk profiles (<c>talk-profiles.json</c>) and their build check: every maker's API the box ships has a simulator camera that
/// answers as such a camera does, and the profile's own read finds an audio output on it.
/// </summary>
public sealed class TalkProfilesTests
{
    private static IReadOnlyCollection<string> Variants => [.. SimulatedCamera.TalkVariants.Keys];

    private static TalkProfiles Read(string json) => TalkProfiles.Load(new MemoryStream(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void A_talk_profile_entry_without_a_simulator_variant_fails_the_build_check()
    {
        TalkProfiles profiles = Read("""
            { "profiles": [ {
                "api": "acme", "label": "Acme audio API", "manufacturers": ["acme"],
                "outputRead": { "path": "/cgi/out", "countPattern": "outputs=(\\d+)" },
                "talk": { "path": "/cgi/talk", "contentType": "audio/basic" },
                "codec": "PCMU", "sampleRate": 8000, "simulator": "acme-talk" } ] }
            """);

        string problem = Assert.Single(profiles.Problems(Variants));

        Assert.Contains("acme profile has no simulator variant", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("//192.0.2.99/cgi/talk")]
    [InlineData("http://192.0.2.99/cgi/talk")]
    [InlineData("/cgi/talk?next=http://192.0.2.99/")]
    [InlineData("/\\192.0.2.99/cgi/talk")]
    [InlineData("cgi/talk")]
    public void A_talk_path_that_is_not_a_plain_path_on_the_cameras_own_address_fails_the_build_check(string path)
    {
        TalkProfiles profiles = Read($$"""
            { "profiles": [ {
                "api": "dahua", "label": "Dahua audio API", "manufacturers": ["dahua"],
                "outputRead": { "path": "/cgi/out", "countPattern": "outputs=(\\d+)" },
                "talk": { "path": "{{path.Replace("\\", "\\\\", StringComparison.Ordinal)}}", "contentType": "audio/basic" },
                "codec": "PCMA", "sampleRate": 8000, "simulator": "dahua-talk" } ] }
            """);

        string problem = Assert.Single(profiles.Problems(Variants));

        Assert.Contains("not a plain path", problem, StringComparison.Ordinal);
        Assert.False(TalkProfile.IsPlainPath(path));
        Assert.True(TalkProfile.IsPlainPath("/cgi-bin/audio.cgi?action=postAudio&httptype=singlepart&channel=1"));
    }

    [Fact]
    public void A_talk_profile_with_a_missing_field_or_a_pattern_without_a_group_fails_the_build_check()
    {
        TalkProfiles profiles = Read("""
            { "profiles": [
              { "api": "bare", "label": "Bare", "manufacturers": ["bare"], "codec": "PCMA", "sampleRate": 8000, "simulator": "dahua-talk" },
              { "api": "nogroup", "label": "No group", "manufacturers": ["nogroup"],
                "outputRead": { "path": "/out", "countPattern": "result=\\d+" }, "talk": { "path": "/talk", "contentType": "x" },
                "codec": "PCMA", "sampleRate": 8000, "simulator": "dahua-talk" } ] }
            """);

        IReadOnlyList<string> problems = profiles.Problems(Variants);

        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, problem => problem.StartsWith("the bare profile lacks", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("no group for the number", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_shipped_talk_profile_has_a_simulator_camera_of_its_maker_whose_api_its_read_finds_an_output_on()
    {
        TalkProfiles shipped = TalkProfiles.Builtin();

        Assert.Empty(shipped.Problems(Variants));
        Assert.NotEmpty(shipped.Profiles);
        foreach (TalkProfile profile in shipped.Profiles)
        {
            SimulatedCamera camera = SimulatedCamera.TalkVariants[profile.Simulator];
            Assert.True(profile.Matches(camera.Manufacturer), $"{profile.Api} does not match its simulator camera's manufacturer {camera.Manufacturer}");

            using var http = new HttpClient(new TalkApiHandler(new HttpTalkResponder(camera)));
            string answer = await http.GetStringAsync(new Uri(new Uri("http://192.0.2.31"), profile.OutputRead.Path));
            Assert.True(profile.OutputCount(answer) > 0, $"{profile.Api}'s read finds no output on its simulator camera");
        }
    }

    [Fact]
    public void The_dahua_profile_reads_the_output_count_spike_v10_saw_and_takes_g711_a_law_at_8_khz()
    {
        TalkProfile dahua = TalkProfiles.Builtin().Named("dahua")!;

        Assert.Equal("/cgi-bin/devAudioOutput.cgi?action=getCollect", dahua.OutputRead.Path);
        Assert.Equal(1, dahua.OutputCount("result=1\r\n"));
        Assert.Equal(0, dahua.OutputCount("result=0\r\n"));
        Assert.Null(dahua.OutputCount("Error\r\nBad Request!\r\n"));
        Assert.Equal(("PCMA", 8000, "Dahua audio API"), (dahua.Codec, dahua.SampleRate, dahua.Label));
        Assert.True(dahua.Matches("Dahua"));
        Assert.False(dahua.Matches("Hikvision"));
    }
}
