using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// A read is on a list when one of a listed identity's texts matches it on the folded forms, an entry's own <c>?</c> standing
/// for one character, never by an edit distance. Texts are synthetic strings in a made-up format.
/// </summary>
public sealed class ListMatcherTests
{
    private static readonly ListEntry[] Entries =
    [
        new("l-banned", "i-van", "QX7KZ93"),
        new("l-staff", "i-van", "QX7KZ93"),
        new("l-staff", "i-bike", "MP4?TR1"),
        new("l-vip", "i-car", "AB1234"),
    ];

    [Fact]
    public void A_read_is_on_every_list_its_identity_is_on_once_each()
    {
        Assert.Equal([new ListMatch("l-banned", "i-van"), new ListMatch("l-staff", "i-van")], ListMatcher.Match("QX7KZ93", Entries));
    }

    [Fact]
    public void Folding_matches_a_confusable_character()
    {
        Assert.Equal([new ListMatch("l-vip", "i-car")], ListMatcher.Match("A81Z34", Entries));
    }

    [Fact]
    public void An_entry_wildcard_stands_for_one_character()
    {
        Assert.Equal([new ListMatch("l-staff", "i-bike")], ListMatcher.Match("MP4XTR1", Entries));
        Assert.Empty(ListMatcher.Match("MP4XXTR1", Entries));
    }

    [Fact]
    public void An_exact_text_wins_over_an_older_one_with_a_wildcard()
    {
        // The older one stands for the read too; the vehicle whose plate it is has it.
        ListEntry[] entries = [new("l-family", "i-any", "QX7KZ9?"), new("l-family", "i-van", "QX7KZ93")];

        Assert.Equal([new ListMatch("l-family", "i-van")], ListMatcher.Match("QX7KZ93", entries));
        Assert.Equal([new ListMatch("l-family", "i-any")], ListMatcher.Match("QX7KZ95", entries));
        Assert.Equal("i-van", ListMatcher.Known("QX7KZ93", entries.Select(entry => (entry.IdentityId, entry.Text))));
        Assert.Equal("i-any", ListMatcher.Known("QX7KZ95", entries.Select(entry => (entry.IdentityId, entry.Text))));
    }

    [Fact]
    public void A_wildcard_on_one_list_never_takes_a_read_whose_very_text_is_known_on_another()
    {
        ListEntry[] entries = [new("l-staff", "i-any", "QX7KZ9?"), new("l-family", "i-van", "QX7KZ93")];

        Assert.Equal([new ListMatch("l-family", "i-van")], ListMatcher.Match("QX7KZ93", entries));
        Assert.Equal([new ListMatch("l-staff", "i-any")], ListMatcher.Match("QX7KZ95", entries));
    }

    [Fact]
    public void One_edit_away_is_no_match()
    {
        Assert.Empty(ListMatcher.Match("QX7KZ9", Entries));
        Assert.Empty(ListMatcher.Match("QX7KZ94", Entries));
    }

    [Fact]
    public void No_text_matches_nothing()
    {
        Assert.Empty(ListMatcher.Match(string.Empty, Entries));
        Assert.Empty(ListMatcher.Match(null, Entries));
    }
}
