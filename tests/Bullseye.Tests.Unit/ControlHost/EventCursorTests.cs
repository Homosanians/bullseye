using System.Buffers.Binary;
using System.Buffers.Text;
using System.Text;
using Bullseye.Control.Host.Integration;
using Bullseye.Security;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class EventCursorTests
{
    private const string Journal = "0123456789abcdef0123456789abcdef";

    private static readonly EventCursors Cursors = With(1);

    /// <summary>The cursors of a server whose key is all of one byte.</summary>
    private static EventCursors With(byte key) => new(new SecretBox([.. Enumerable.Repeat(key, 32)], SecretPurposes.EventCursor));

    [Fact]
    public void Two_cursors_of_one_place_differ_and_both_work()
    {
        var place = new EventCursor(Journal, 1234);

        string first = Cursors.Seal(place);
        string second = Cursors.Seal(place);

        Assert.NotEqual(first, second);
        Assert.Equal((place, place), (Cursors.Open(first), Cursors.Open(second)));
    }

    /// <summary>A program limited to one camera could tell from the number, or from how long it is, that something happens at another.</summary>
    [Fact]
    public void Nothing_of_the_place_can_be_read_from_a_cursor()
    {
        const long Change = 1_791_878_400_001;
        byte[] bytes = Base64Url.DecodeFromChars(Cursors.Seal(new EventCursor(Journal, Change)));
        byte[] big = new byte[8], little = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(big, Change);
        BinaryPrimitives.WriteInt64LittleEndian(little, Change);

        // The number's own bytes are looked for without the zeros in front, which a shorter form would leave out.
        foreach (byte[] told in new[] { Encoding.UTF8.GetBytes(Journal), Convert.FromHexString(Journal), Encoding.UTF8.GetBytes("1791878400001"), big[2..], little[..6] })
        {
            Assert.Equal(-1, bytes.AsSpan().IndexOf(told));
        }

        Assert.Single(new[] { 0, 1, 999, Change, long.MaxValue }.Select(change => Cursors.Seal(new EventCursor(Journal, change)).Length).Distinct());
    }

    [Fact]
    public void A_cursor_of_another_key_or_sealed_for_something_else_reads_as_none()
    {
        var place = new EventCursor(Journal, 1234);
        var elsewhere = new EventCursors(new SecretBox([.. Enumerable.Repeat((byte)1, 32)], SecretPurposes.PlainHttpCookie));

        Assert.Null(Cursors.Open(With(2).Seal(place)));
        Assert.Null(Cursors.Open(elsewhere.Seal(place)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(987_654_321)]
    [InlineData(long.MaxValue)]
    public void A_cursor_comes_back_as_it_was_given(long change)
    {
        var cursor = new EventCursor(Journal, change);

        string text = Cursors.Seal(cursor);

        Assert.Equal(cursor, Cursors.Open(text));

        // It goes in an address as it is.
        Assert.Matches("^[A-Za-z0-9_-]+$", text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0")]
    [InlineData("not a cursor")]
    [InlineData("AAAA")]
    [InlineData("💥")]
    public void What_is_no_cursor_reads_as_none(string? text) => Assert.Null(Cursors.Open(text));

    [Fact]
    public void A_very_long_text_reads_as_none() => Assert.Null(Cursors.Open(new string('A', 1_000_000)));

    [Fact]
    public void A_cursor_cut_anywhere_reads_as_none()
    {
        string text = Cursors.Seal(new EventCursor(Journal, 1234));
        Assert.NotNull(Cursors.Open(text));

        for (int length = 0; length < text.Length; length++)
        {
            Assert.Null(Cursors.Open(text[..length]));
            Assert.Null(Cursors.Open(text[(text.Length - length)..]));
        }
    }

    [Fact]
    public void A_cursor_with_any_character_changed_reads_as_none()
    {
        string text = Cursors.Seal(new EventCursor(Journal, 1234));
        Assert.NotNull(Cursors.Open(text));

        for (int at = 0; at < text.Length; at++)
        {
            foreach (char other in "ABab01_-=")
            {
                if (other != text[at])
                {
                    Assert.Null(Cursors.Open(text[..at] + other + text[(at + 1)..]));
                }
            }
        }

        Assert.Null(Cursors.Open(text + "A"));
        Assert.Null(Cursors.Open(text + "="));
        Assert.Null(Cursors.Open(" " + text));
    }
}
