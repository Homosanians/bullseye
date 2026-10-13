using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.Security;

public class MediaTicketTests
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));

    [Fact]
    public void A_ticket_names_the_camera_the_stream_and_the_use_it_was_issued_for()
    {
        var signer = new MediaTicketSigner(Key, _time);

        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));

        Assert.True(signer.TryRead(ticket, out MediaTicket? read));
        Assert.Equal(new MediaTicket("gate", "sub", MediaTicket.UseLive, _time.GetUtcNow().AddSeconds(60)), read);
    }

    [Fact]
    public void A_ticket_is_refused_once_its_time_is_up()
    {
        var signer = new MediaTicketSigner(Key, _time);
        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));

        _time.Advance(TimeSpan.FromSeconds(61));

        Assert.False(signer.TryRead(ticket, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-ticket")]
    [InlineData("a.b")]
    [InlineData("!!!.???")]
    public void Anything_that_is_not_a_ticket_is_refused_without_throwing(string? text)
    {
        Assert.False(new MediaTicketSigner(Key, _time).TryRead(text, out _));
    }

    [Fact]
    public void A_ticket_changed_in_any_character_or_signed_with_another_key_is_refused()
    {
        var signer = new MediaTicketSigner(Key, _time);
        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));

        for (int i = 0; i < ticket.Length; i++)
        {
            char other = ticket[i] == 'A' ? 'B' : 'A';
            Assert.False(signer.TryRead(ticket[..i] + other + ticket[(i + 1)..], out _), $"character {i}");
        }

        Assert.False(new MediaTicketSigner(new byte[32], _time).TryRead(ticket, out _));
    }

    [Fact]
    public void A_camera_id_cannot_smuggle_a_second_field_into_the_ticket()
    {
        var signer = new MediaTicketSigner(Key, _time);

        Assert.Throws<ArgumentException>(() => signer.Issue("gate\nmain", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60)));
    }

    /// <summary>
    /// The ticket both hosts must agree on, worked out outside this code base with Python's hmac, hashlib
    /// and base64 modules: key bytes 1 to 32, payload "bullseye-media-ticket-v1\ngate\nsub\nlive\n1791878460", HMAC-SHA256, both
    /// parts base64url without padding.
    /// </summary>
    [Fact]
    public void A_ticket_is_the_payload_and_its_hmac_sha256_in_base64url_joined_by_a_dot()
    {
        var signer = new MediaTicketSigner(Key, _time);

        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));

        Assert.Equal("YnVsbHNleWUtbWVkaWEtdGlja2V0LXYxCmdhdGUKc3ViCmxpdmUKMTc5MTg3ODQ2MA.2xjxQMORDcc-nb-hVT_XTJIuyocid6cIXhx_4aSglS4", ticket);
    }

    [Fact]
    public void A_ticket_is_good_until_the_second_before_it_expires_and_refused_from_that_second_on()
    {
        var signer = new MediaTicketSigner(Key, _time);
        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));

        _time.Advance(TimeSpan.FromSeconds(59));
        Assert.True(signer.TryRead(ticket, out _));

        _time.Advance(TimeSpan.FromMilliseconds(999));
        Assert.True(signer.TryRead(ticket, out _));

        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.False(signer.TryRead(ticket, out _));
    }

    [Fact]
    public void A_refused_ticket_gives_nothing_back()
    {
        var signer = new MediaTicketSigner(Key, _time);
        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));
        _time.Advance(TimeSpan.FromSeconds(60));

        Assert.False(signer.TryRead(ticket, out MediaTicket? read));
        Assert.Null(read);
    }

    [Fact]
    public void Every_other_character_in_every_place_is_refused()
    {
        var signer = new MediaTicketSigner(Key, _time);
        string ticket = signer.Issue("gate", "main", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60));

        for (int i = 0; i < ticket.Length; i++)
        {
            foreach (char other in Alphabet + ".=+/ ")
            {
                if (other != ticket[i])
                {
                    Assert.False(signer.TryRead(ticket[..i] + other + ticket[(i + 1)..], out _), $"character {i} as '{other}'");
                }
            }
        }
    }

    [Fact]
    public void Another_spelling_of_the_same_bytes_is_refused()
    {
        var signer = new MediaTicketSigner(Key, _time);

        // Camera "ga" makes a payload whose last base64url character has bits to spare, as the signature's always has.
        string ticket = signer.Issue("ga", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));
        int dot = ticket.IndexOf('.', StringComparison.Ordinal);
        string payload = ticket[..dot];
        string signature = ticket[(dot + 1)..];

        Assert.True(signer.TryRead(ticket, out _));
        Assert.NotEqual(0, payload.Length % 4);
        Assert.False(signer.TryRead(ticket + "=", out _), "padding");
        Assert.False(signer.TryRead(payload + "." + signature + "==", out _), "padding");
        Assert.False(signer.TryRead(payload + new string('=', 4 - (payload.Length % 4)) + "." + signature, out _), "padded payload");
        Assert.False(signer.TryRead(" " + ticket, out _), "space before");
        Assert.False(signer.TryRead(ticket + " ", out _), "space after");
        Assert.False(signer.TryRead(ticket + "\n", out _), "line break after");
        Assert.False(signer.TryRead(ticket.Insert(dot, " "), out _), "space inside");
        Assert.False(signer.TryRead(ticket.Insert(5, "\r\n"), out _), "line break inside");
        Assert.False(signer.TryRead(payload + "." + SpareBitsSet(signature), out _), "spare bits of the signature");
        Assert.False(signer.TryRead(SpareBitsSet(payload) + "." + signature, out _), "spare bits of the payload");
        Assert.False(signer.TryRead(ticket + ".", out _), "a second dot");
        Assert.False(signer.TryRead(ticket + "." + signature, out _), "a third part");
    }

    [Fact]
    public void The_plain_base64_spelling_is_refused()
    {
        var signer = new MediaTicketSigner(Key, _time);

        // Look for a ticket whose base64url holds '-' or '_', then spell those the plain base64 way.
        for (int i = 0; i < 100; i++)
        {
            string ticket = signer.Issue("gate-" + i, "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));
            if (ticket.Contains('-', StringComparison.Ordinal) || ticket.Contains('_', StringComparison.Ordinal))
            {
                Assert.True(signer.TryRead(ticket, out _));
                Assert.False(signer.TryRead(ticket.Replace('-', '+').Replace('_', '/'), out _));
                return;
            }
        }

        Assert.Fail("No ticket out of a hundred held '-' or '_'.");
    }

    [Fact]
    public void The_signature_of_one_ticket_does_not_carry_another_payload()
    {
        var signer = new MediaTicketSigner(Key, _time);
        string[] live = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60)).Split('.');
        string[] recordings = signer.Issue("gate", "sub", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60)).Split('.');
        string[] yard = signer.Issue("yard", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60)).Split('.');
        string[] later = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromDays(1)).Split('.');

        Assert.False(signer.TryRead(recordings[0] + "." + live[1], out _));
        Assert.False(signer.TryRead(yard[0] + "." + live[1], out _));
        Assert.False(signer.TryRead(later[0] + "." + live[1], out _));
    }

    [Fact]
    public void A_signature_cut_short_or_left_out_is_refused()
    {
        var signer = new MediaTicketSigner(Key, _time);
        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));
        int dot = ticket.IndexOf('.', StringComparison.Ordinal);

        for (int length = 0; length < ticket.Length; length++)
        {
            Assert.False(signer.TryRead(ticket[..length], out _), $"cut to {length}");
        }

        Assert.False(signer.TryRead(ticket[dot..], out _), "no payload");
        Assert.False(signer.TryRead(ticket[(dot + 1)..], out _), "the signature alone");
    }

    [Theory]
    [InlineData("gate\nsub\nlive")]
    [InlineData("gate\nsub\nlive\n1791878460\nmore")]
    [InlineData("gate\nsub\nlive\nsoon")]
    [InlineData("gate\nsub\nlive\n")]
    [InlineData("gate\nsub\nlive\n-1791878460")]
    [InlineData("gate\nsub\nlive\n+1791878460")]
    [InlineData("gate\nsub\nlive\n 1791878460")]
    [InlineData("gate\nsub\nlive\n1791878460.5")]
    [InlineData("gate\nsub\nlive\n99999999999999")]
    [InlineData("gate\nsub\nlive\n9223372036854775807")]
    [InlineData("gate\nsub\nlive\n99999999999999999999999999")]
    [InlineData("\nsub\nlive\n1791878460")]
    [InlineData("gate\n\nlive\n1791878460")]
    [InlineData("gate\nsub\n\n1791878460")]
    [InlineData("")]
    public void A_payload_whose_lines_after_the_first_are_not_four_good_ones_is_refused_without_throwing_even_when_correctly_signed(string payload)
    {
        Assert.False(new MediaTicketSigner(Key, _time).TryRead(Signed(Encoding.UTF8.GetBytes(payload)), out _));
    }

    [Fact]
    public void A_correctly_signed_payload_of_the_ticket_line_and_four_good_lines_made_by_hand_is_accepted()
    {
        // Shows that the helper of the test above signs the way the signer does, so its refusals are for the payload.
        Assert.True(new MediaTicketSigner(Key, _time).TryRead(Signed(Encoding.UTF8.GetBytes("gate\nsub\nlive\n1791878460")), out MediaTicket? read));
        Assert.Equal("gate", read.CameraId);
    }

    [Fact]
    public void A_correctly_signed_payload_that_is_not_text_is_refused_without_throwing()
    {
        byte[] payload = [.. Encoding.UTF8.GetBytes("gate"), 0xFF, 0xFE, .. Encoding.UTF8.GetBytes("\nsub\nlive\n1791878460")];

        Assert.False(new MediaTicketSigner(Key, _time).TryRead(Signed(payload), out _));
    }

    [Fact]
    public void A_ticket_longer_than_1024_characters_is_neither_issued_nor_read()
    {
        var signer = new MediaTicketSigner(Key, _time);
        string longest = new('c', 680);

        Assert.True(signer.TryRead(signer.Issue(longest, "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60)), out _));
        Assert.Throws<ArgumentException>(() => signer.Issue(new string('c', 800), "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60)));
        Assert.False(signer.TryRead(Signed(Encoding.UTF8.GetBytes(new string('c', 800) + "\nsub\nlive\n1791878460")), out _));
    }

    [Theory]
    [InlineData("", "sub", "live")]
    [InlineData("gate", "", "live")]
    [InlineData("gate", "sub", "")]
    [InlineData("gate", "sub\nmain", "live")]
    [InlineData("gate", "sub", "live\nrecordings")]
    [InlineData("gate\n", "sub", "live")]
    public void A_field_that_is_empty_or_holds_a_line_break_is_not_issued(string cameraId, string stream, string use)
    {
        var signer = new MediaTicketSigner(Key, _time);

        Assert.ThrowsAny<ArgumentException>(() => signer.Issue(cameraId, stream, use, TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void A_field_that_is_not_text_is_not_issued()
    {
        var signer = new MediaTicketSigner(Key, _time);

        // Half of a surrogate pair has no UTF-8 form. It is made here because an attribute cannot carry one.
        string halfPair = "gate" + (char)0xD800;

        Assert.ThrowsAny<ArgumentException>(() => signer.Issue(halfPair, "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60)));
        Assert.ThrowsAny<ArgumentException>(() => signer.Issue("gate", halfPair, MediaTicket.UseLive, TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void A_missing_field_is_not_issued()
    {
        var signer = new MediaTicketSigner(Key, _time);

        Assert.Throws<ArgumentNullException>(() => signer.Issue(null!, "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60)));
        Assert.Throws<ArgumentNullException>(() => signer.Issue("gate", null!, MediaTicket.UseLive, TimeSpan.FromSeconds(60)));
        Assert.Throws<ArgumentNullException>(() => signer.Issue("gate", "sub", null!, TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void A_ticket_that_would_never_be_good_is_not_issued()
    {
        var signer = new MediaTicketSigner(Key, _time);

        Assert.Throws<ArgumentOutOfRangeException>(() => signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromDays(4_000_000)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(999)]
    [InlineData(1001)]
    [InlineData(1500)]
    [InlineData(59_999)]
    [InlineData(60_001)]
    public void A_lifetime_that_is_not_whole_seconds_is_refused_and_not_rounded(int milliseconds)
    {
        var signer = new MediaTicketSigner(Key, _time);

        ArgumentOutOfRangeException refused = Assert.Throws<ArgumentOutOfRangeException>(
            () => signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromMilliseconds(milliseconds)));

        Assert.Equal("lifetime", refused.ParamName);
        Assert.Contains("whole seconds", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_lifetime_of_one_tick_more_than_a_second_is_refused()
    {
        var signer = new MediaTicketSigner(Key, _time);

        Assert.Throws<ArgumentOutOfRangeException>(() => signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromTicks(TimeSpan.TicksPerSecond + 1)));
    }

    [Fact]
    public void A_ticket_of_one_second_is_issued_and_read()
    {
        var signer = new MediaTicketSigner(Key, _time);

        Assert.True(signer.TryRead(signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(1)), out MediaTicket? read));
        Assert.Equal(_time.GetUtcNow().AddSeconds(1), read.ExpiresUtc);
    }

    [Fact]
    public void A_ticket_of_sixty_seconds_issued_late_in_a_second_lives_a_little_over_fifty_nine()
    {
        var signer = new MediaTicketSigner(Key, _time);
        DateTimeOffset wholeSecond = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromMilliseconds(900));

        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));

        // The expiry is the second the issue fell in plus the lifetime: the part of that second already gone is lost.
        Assert.True(signer.TryRead(ticket, out MediaTicket? read));
        Assert.Equal(wholeSecond.AddSeconds(60), read.ExpiresUtc);

        _time.Advance(TimeSpan.FromMilliseconds(59_099));
        Assert.True(signer.TryRead(ticket, out _));

        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.False(signer.TryRead(ticket, out _));
    }

    [Fact]
    public void A_ticket_is_read_for_what_is_asked_only_when_it_is_for_exactly_that()
    {
        var signer = new MediaTicketSigner(Key, _time);
        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));

        Assert.True(signer.TryRead(ticket, "gate", "sub", MediaTicket.UseLive, out MediaTicket? read));
        Assert.Equal(new MediaTicket("gate", "sub", MediaTicket.UseLive, _time.GetUtcNow().AddSeconds(60)), read);
    }

    [Theory]
    [InlineData("yard", "sub", "live")]
    [InlineData("gate", "main", "live")]
    [InlineData("gate", "sub", "recordings")]
    [InlineData("Gate", "sub", "live")]
    [InlineData("gate", "SUB", "live")]
    [InlineData("gate", "sub", "Live")]
    [InlineData("gate ", "sub", "live")]
    [InlineData("gat", "sub", "live")]
    [InlineData("", "sub", "live")]
    [InlineData("gate", "", "live")]
    [InlineData("gate", "sub", "")]
    [InlineData("sub", "gate", "live")]
    [InlineData(null, "sub", "live")]
    [InlineData("gate", null, "live")]
    [InlineData("gate", "sub", null)]
    public void A_good_ticket_for_something_else_is_refused_and_gives_nothing_back(string? cameraId, string? stream, string? use)
    {
        var signer = new MediaTicketSigner(Key, _time);
        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));

        Assert.False(signer.TryRead(ticket, cameraId!, stream!, use!, out MediaTicket? read));
        Assert.Null(read);
    }

    [Fact]
    public void Asking_for_the_right_thing_does_not_make_a_bad_ticket_good()
    {
        var signer = new MediaTicketSigner(Key, _time);
        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));
        string changed = ticket[..^1] + (ticket[^1] == 'A' ? 'E' : 'A');

        Assert.False(signer.TryRead(changed, "gate", "sub", MediaTicket.UseLive, out _));
        Assert.False(signer.TryRead(null, "gate", "sub", MediaTicket.UseLive, out _));
        Assert.False(signer.TryRead("not-a-ticket", "gate", "sub", MediaTicket.UseLive, out _));
        Assert.False(new MediaTicketSigner(new byte[32], _time).TryRead(ticket, "gate", "sub", MediaTicket.UseLive, out _));

        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.False(signer.TryRead(ticket, "gate", "sub", MediaTicket.UseLive, out _));
    }

    [Theory]
    [InlineData("gate\nsub\nlive\n1791878460")]
    [InlineData("bullseye-media-ticket-v2\ngate\nsub\nlive\n1791878460")]
    [InlineData("bullseye-media-ticket-v10\ngate\nsub\nlive\n1791878460")]
    [InlineData("Bullseye-media-ticket-v1\ngate\nsub\nlive\n1791878460")]
    [InlineData("bullseye-media-ticket-v1 \ngate\nsub\nlive\n1791878460")]
    [InlineData("bullseye-media-ticket-v1\r\ngate\nsub\nlive\n1791878460")]
    [InlineData("v1\ngate\nsub\nlive\n1791878460")]
    [InlineData("\ngate\nsub\nlive\n1791878460")]
    [InlineData("gate\nsub\nlive\n1791878460\nbullseye-media-ticket-v1")]
    [InlineData("bullseye-media-ticket-v1\nbullseye-media-ticket-v1\ngate\nsub\nlive\n1791878460")]
    public void A_correctly_signed_payload_that_does_not_begin_with_the_ticket_line_is_refused(string payload)
    {
        Assert.False(new MediaTicketSigner(Key, _time).TryRead(SignedWhole(Encoding.UTF8.GetBytes(payload)), out _));
    }

    [Theory]
    [InlineData("gate\nsub\nlive\n01791878460")]
    [InlineData("gate\nsub\nlive\n001791878460")]
    [InlineData("gate\nsub\nlive\n00000000000000000001791878460")]
    public void An_expiry_spelled_with_zeros_in_front_is_refused(string rest)
    {
        Assert.False(new MediaTicketSigner(Key, _time).TryRead(Signed(Encoding.UTF8.GetBytes(rest)), out _));
    }

    /// <summary>
    /// Test Case 2 of RFC 4231, for the primitive a ticket is signed with. The expected value is the
    /// RFC's and was also worked out with Python's hmac and hashlib modules. The signer itself cannot
    /// take the vector: its key is four bytes, and the signer refuses a key under 32.
    /// </summary>
    [Fact]
    public void The_platforms_hmac_sha256_gives_the_standard_vector()
    {
        byte[] mac = HMACSHA256.HashData("Jefe"u8, "what do ya want for nothing?"u8);

        Assert.Equal("5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843", Convert.ToHexStringLower(mac));
    }

    [Fact]
    public void Text_outside_ascii_is_carried_as_it_is()
    {
        var signer = new MediaTicketSigner(Key, _time);

        Assert.True(signer.TryRead(signer.Issue("ворота", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60)), out MediaTicket? read));
        Assert.Equal("ворота", read.CameraId);
    }

    [Fact]
    public void The_one_who_checks_goes_by_its_own_clock()
    {
        var issuer = new MediaTicketSigner(Key, _time);
        var late = new MediaTicketSigner(Key, new ManualTimeProvider(_time.GetUtcNow().AddSeconds(60)));
        var early = new MediaTicketSigner(Key, new ManualTimeProvider(_time.GetUtcNow().AddHours(-1)));
        string ticket = issuer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));

        Assert.False(late.TryRead(ticket, out _));
        Assert.True(early.TryRead(ticket, out _));
    }

    [Fact]
    public void A_key_shorter_than_32_bytes_is_refused_and_so_is_none()
    {
        Assert.Throws<ArgumentException>(() => new MediaTicketSigner(new byte[31], _time));
        Assert.Throws<ArgumentException>(() => new MediaTicketSigner([], _time));
        Assert.Throws<ArgumentNullException>(() => new MediaTicketSigner(null!, _time));
        Assert.Throws<ArgumentNullException>(() => new MediaTicketSigner(Key, null!));
    }

    [Fact]
    public void A_key_that_differs_in_one_bit_refuses_the_ticket()
    {
        string ticket = new MediaTicketSigner(Key, _time).Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));
        byte[] other = [.. Key];
        other[0] ^= 1;

        Assert.False(new MediaTicketSigner(other, _time).TryRead(ticket, out _));
    }

    [Fact]
    public void The_signer_keeps_its_own_copy_of_the_key_and_does_not_print_it()
    {
        byte[] key = [.. Key];
        var signer = new MediaTicketSigner(key, _time);
        string ticket = signer.Issue("gate", "sub", MediaTicket.UseLive, TimeSpan.FromSeconds(60));

        Array.Clear(key);

        Assert.True(signer.TryRead(ticket, out _));
        Assert.Equal(typeof(MediaTicketSigner).FullName, signer.ToString());
    }

    /// <summary>A ticket whose payload is the first line every ticket has and then <paramref name="rest"/>, correctly signed.</summary>
    private static string Signed(byte[] rest) => SignedWhole([.. "bullseye-media-ticket-v1\n"u8, .. rest]);

    /// <summary>A ticket for any payload at all, signed with the test key by the platform's HMAC directly.</summary>
    private static string SignedWhole(byte[] payload) =>
        Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(Key, payload));

    /// <summary>The same base64url text with a spare bit of its last character set: a lenient decoder reads the same bytes.</summary>
    private static string SpareBitsSet(string text)
    {
        Assert.NotEqual(0, text.Length % 4);
        int last = Alphabet.IndexOf(text[^1], StringComparison.Ordinal);
        Assert.Equal(0, last & 1);
        return text[..^1] + Alphabet[last | 1];
    }
}
