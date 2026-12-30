using Bullseye.Control.Host.Integration;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class EventCursorTests
{
    private const string Journal = "0123456789abcdef0123456789abcdef";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(987_654_321)]
    [InlineData(long.MaxValue)]
    public void A_cursor_comes_back_as_it_was_given(long change)
    {
        var cursor = new EventCursor(Journal, change);

        string text = cursor.ToString();

        Assert.Equal(cursor, EventCursor.Read(text));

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
    public void What_is_no_cursor_reads_as_none(string? text) => Assert.Null(EventCursor.Read(text));

    [Fact]
    public void A_very_long_text_reads_as_none() => Assert.Null(EventCursor.Read(new string('A', 1_000_000)));

    [Fact]
    public void A_cursor_cut_anywhere_reads_as_none()
    {
        string text = new EventCursor(Journal, 1234).ToString();
        Assert.NotNull(EventCursor.Read(text));

        for (int length = 0; length < text.Length; length++)
        {
            Assert.Null(EventCursor.Read(text[..length]));
            Assert.Null(EventCursor.Read(text[(text.Length - length)..]));
        }
    }

    [Fact]
    public void A_cursor_with_any_character_changed_reads_as_none()
    {
        string text = new EventCursor(Journal, 1234).ToString();
        Assert.NotNull(EventCursor.Read(text));

        for (int at = 0; at < text.Length; at++)
        {
            foreach (char other in "ABab01_-=")
            {
                if (other != text[at])
                {
                    Assert.Null(EventCursor.Read(text[..at] + other + text[(at + 1)..]));
                }
            }
        }

        Assert.Null(EventCursor.Read(text + "A"));
        Assert.Null(EventCursor.Read(text + "="));
        Assert.Null(EventCursor.Read(" " + text));
    }
}
