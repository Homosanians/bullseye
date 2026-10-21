using Bullseye.Tools.CameraSim.Onvif;

namespace Bullseye.Tests.Unit.CameraSim;

/// <summary>
/// The simulator's GOP-15 streams: a loop of one clip variant, which changes to the variant whose
/// keyframe comes first when the camera is asked for a keyframe, the pictures going on unbroken.
/// </summary>
public class SwitchedFeedTests
{
    private const int Length = 30;

    /// <summary>A variant whose frames say which clip frame they are (one byte), with its one keyframe at clip frame <paramref name="offset"/>.</summary>
    private static ClipVariant Variant(int offset) => new(
        offset,
        [.. Enumerable.Range(0, Length).Select(local => new[] { (byte)((offset + local) % Length) })],
        [.. Enumerable.Range(0, Length).Select(local => local == 0)]);

    private static SwitchedFeed Feed() => new("gop15/main", [Variant(0), Variant(10), Variant(20)]);

    [Fact]
    public void A_stream_never_asked_loops_one_variant_with_one_keyframe_per_loop()
    {
        SwitchedFeed feed = Feed();

        (byte[] Frame, bool Keyframe)[] frames = [.. Enumerable.Range(0, 2 * Length).Select(_ => feed.Next())];

        Assert.Equal(Enumerable.Range(0, 2 * Length).Select(i => (byte)(i % Length)), frames.Select(frame => frame.Frame[0]));
        Assert.Equal([0, Length], frames.Select((frame, i) => (frame, i)).Where(pair => pair.frame.Keyframe).Select(pair => pair.i));
    }

    [Fact]
    public void Asked_for_a_keyframe_it_sends_the_soonest_one_of_any_variant_and_the_pictures_go_on_unbroken()
    {
        SwitchedFeed feed = Feed();
        for (int i = 0; i < 3; i++)
        {
            feed.Next();
        }

        feed.RequestKeyframe();
        (byte[] Frame, bool Keyframe)[] frames = [.. Enumerable.Range(0, 30).Select(_ => feed.Next())];

        // Frames 3 to 32 of the clip: the keyframe comes at clip frame 10, the next variant's,
        // and the next one a whole clip later, at 40.
        Assert.Equal(Enumerable.Range(3, 30).Select(i => (byte)(i % Length)), frames.Select(frame => frame.Frame[0]));
        Assert.Equal([7], frames.Select((frame, i) => (frame, i)).Where(pair => pair.frame.Keyframe).Select(pair => pair.i));
        Assert.Equal(1, feed.Honoured);
    }

    [Fact]
    public void A_request_at_a_keyframe_of_another_variant_is_honoured_there_at_once()
    {
        SwitchedFeed feed = Feed();
        for (int i = 0; i < 20; i++)
        {
            feed.Next();
        }

        feed.RequestKeyframe();

        (byte[] frame, bool keyframe) = feed.Next();

        Assert.Equal(((byte)20, true), (frame[0], keyframe));
        Assert.False(feed.Next().Keyframe);
    }

    [Fact]
    public void Variants_are_read_from_annex_b_files_cut_at_their_delimiters()
    {
        byte[] aud = [0, 0, 0, 1, 0x09, 0xF0];
        byte[] idr = [0, 0, 0, 1, 0x65, 0x88];
        byte[] slice = [0, 0, 0, 1, 0x41, 0x9A];

        ClipVariant variant = SwitchedFeed.Split(15, [.. aud, .. idr, .. aud, .. slice, .. aud, .. slice]);

        Assert.Equal(15, variant.Offset);
        Assert.Equal([true, false, false], variant.Keyframes);
        Assert.Equal([[.. aud, .. idr], [.. aud, .. slice], [.. aud, .. slice]], variant.Frames);
    }

    [Fact]
    public void Variants_of_other_lengths_or_without_a_keyframe_first_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new SwitchedFeed("x", [Variant(0), new ClipVariant(5, [[1]], [true])]));
        Assert.Throws<ArgumentException>(() => new SwitchedFeed("x", [new ClipVariant(0, [[1], [2]], [false, true])]));
    }
}
