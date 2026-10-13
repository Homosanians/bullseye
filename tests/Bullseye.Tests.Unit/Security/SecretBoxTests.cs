using System.Text;
using Bullseye.Security;

namespace Bullseye.Tests.Unit.Security;

public class SecretBoxTests
{
    private const int HeaderLength = 1 + 12 + 16;

    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly byte[] Secret = Encoding.UTF8.GetBytes("sim-password");
    private static readonly byte[] Camera = Encoding.UTF8.GetBytes("gate");

    [Fact]
    public void What_is_sealed_opens_to_the_same_bytes()
    {
        var box = new SecretBox(Key);

        Assert.Equal(Secret, box.Open(box.Seal(Secret, Camera), Camera));
    }

    [Fact]
    public void Sealing_the_same_secret_twice_gives_different_bytes_and_neither_shows_it()
    {
        var box = new SecretBox(Key);

        byte[] first = box.Seal(Secret, Camera);
        byte[] second = box.Seal(Secret, Camera);

        Assert.NotEqual(first, second);
        Assert.DoesNotContain("sim-password", Encoding.Latin1.GetString(first), StringComparison.Ordinal);
    }

    [Fact]
    public void A_secret_sealed_for_one_camera_does_not_open_for_another()
    {
        var box = new SecretBox(Key);

        Assert.Throws<SecretBoxException>(() => box.Open(box.Seal(Secret, Camera), Encoding.UTF8.GetBytes("yard")));
    }

    [Fact]
    public void A_changed_byte_a_short_input_and_another_key_all_fail_the_same_way()
    {
        var box = new SecretBox(Key);
        byte[] sealedData = box.Seal(Secret, Camera);
        byte[] changed = [.. sealedData];
        changed[^1] ^= 1;

        Assert.Throws<SecretBoxException>(() => box.Open(changed, Camera));
        Assert.Throws<SecretBoxException>(() => box.Open([1, 2, 3], Camera));
        Assert.Throws<SecretBoxException>(() => new SecretBox(new byte[32]).Open(sealedData, Camera));
    }

    [Fact]
    public void A_key_that_is_not_32_bytes_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new SecretBox(new byte[16]));
        Assert.Throws<ArgumentException>(() => new SecretBox(new byte[24]));
        Assert.Throws<ArgumentException>(() => new SecretBox(new byte[33]));
        Assert.Throws<ArgumentException>(() => new SecretBox([]));
    }

    /// <summary>
    /// Test Case 16 of "The Galois/Counter Mode of Operation (GCM)" by McGrew and Viega: a 256-bit key,
    /// a 96-bit nonce, associated data and a 128-bit tag. Laid out as version, nonce, tag, ciphertext,
    /// it must open to the plaintext of the vector, which pins both the cipher and the layout.
    /// </summary>
    [Fact]
    public void A_standard_vector_laid_out_as_version_nonce_tag_ciphertext_opens_to_its_plaintext()
    {
        byte[] key = Convert.FromHexString("feffe9928665731c6d6a8f9467308308feffe9928665731c6d6a8f9467308308");
        byte[] nonce = Convert.FromHexString("cafebabefacedbaddecaf888");
        byte[] plaintext = Convert.FromHexString("d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39");
        byte[] associated = Convert.FromHexString("feedfacedeadbeeffeedfacedeadbeefabaddad2");
        byte[] ciphertext = Convert.FromHexString("522dc1f099567d07f47f37a32a84427d643a8cdcbfe5c0c97598a2bd2555d1aa8cb08e48590dbb3da7b08b1056828838c5f61e6393ba7a0abcc9f662");
        byte[] tag = Convert.FromHexString("76fc6ece0f4e1768cddf8853bb2d551b");

        Assert.Equal(plaintext, new SecretBox(key).Open([1, .. nonce, .. tag, .. ciphertext], associated));
    }

    [Fact]
    public void The_sealed_bytes_are_the_secret_and_29_more_starting_with_the_version()
    {
        byte[] sealedData = new SecretBox(Key).Seal(Secret, Camera);

        Assert.Equal(HeaderLength + Secret.Length, sealedData.Length);
        Assert.Equal(1, sealedData[0]);
    }

    [Fact]
    public void A_thousand_seals_use_a_thousand_different_nonces()
    {
        var box = new SecretBox(Key);
        var nonces = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < 1000; i++)
        {
            nonces.Add(Convert.ToHexString(box.Seal(Secret, Camera), 1, 12));
        }

        Assert.Equal(1000, nonces.Count);
    }

    [Fact]
    public void A_change_of_any_one_bit_anywhere_is_refused()
    {
        var box = new SecretBox(Key);
        byte[] sealedData = box.Seal(Secret, Camera);

        // Covers the version (byte 0), the nonce (1 to 12), the tag (13 to 28) and the ciphertext (the rest).
        for (int bit = 0; bit < sealedData.Length * 8; bit++)
        {
            byte[] changed = [.. sealedData];
            changed[bit / 8] ^= (byte)(1 << (bit % 8));

            Assert.Throws<SecretBoxException>(() => box.Open(changed, Camera));
        }
    }

    [Fact]
    public void A_change_of_any_one_bit_of_the_associated_data_is_refused()
    {
        var box = new SecretBox(Key);
        byte[] sealedData = box.Seal(Secret, Camera);

        for (int bit = 0; bit < Camera.Length * 8; bit++)
        {
            byte[] other = [.. Camera];
            other[bit / 8] ^= (byte)(1 << (bit % 8));

            Assert.Throws<SecretBoxException>(() => box.Open(sealedData, other));
        }

        Assert.Throws<SecretBoxException>(() => box.Open(sealedData, []));
        Assert.Throws<SecretBoxException>(() => box.Open(sealedData, [.. Camera, 0]));
        Assert.Throws<SecretBoxException>(() => box.Open(sealedData, Camera.AsSpan(0, Camera.Length - 1)));
    }

    [Fact]
    public void Input_cut_short_at_any_length_is_refused()
    {
        var box = new SecretBox(Key);
        byte[] sealedData = box.Seal(Secret, Camera);

        for (int length = 0; length < sealedData.Length; length++)
        {
            byte[] cut = sealedData[..length];

            Assert.Throws<SecretBoxException>(() => box.Open(cut, Camera));
        }
    }

    [Fact]
    public void Input_with_a_byte_added_and_input_of_another_version_are_refused()
    {
        var box = new SecretBox(Key);
        byte[] sealedData = box.Seal(Secret, Camera);
        byte[] versionTwo = [.. sealedData];
        versionTwo[0] = 2;
        byte[] versionZero = [.. sealedData];
        versionZero[0] = 0;

        Assert.Throws<SecretBoxException>(() => box.Open([.. sealedData, 0], Camera));
        Assert.Throws<SecretBoxException>(() => box.Open(versionTwo, Camera));
        Assert.Throws<SecretBoxException>(() => box.Open(versionZero, Camera));
    }

    [Fact]
    public void A_key_that_differs_in_one_bit_does_not_open()
    {
        byte[] sealedData = new SecretBox(Key).Seal(Secret, Camera);
        byte[] other = [.. Key];
        other[31] ^= 0x80;

        Assert.Throws<SecretBoxException>(() => new SecretBox(other).Open(sealedData, Camera));
    }

    [Fact]
    public void An_empty_secret_and_empty_associated_data_seal_and_open()
    {
        var box = new SecretBox(Key);

        byte[] sealedData = box.Seal([], []);

        Assert.Equal(HeaderLength, sealedData.Length);
        Assert.Empty(box.Open(sealedData, []));
        Assert.Throws<SecretBoxException>(() => box.Open(sealedData, Camera));
    }

    [Fact]
    public void Every_failure_says_the_same_and_names_no_cause()
    {
        var box = new SecretBox(Key);
        byte[] sealedData = box.Seal(Secret, Camera);
        byte[] changed = [.. sealedData];
        changed[^1] ^= 1;
        byte[] otherVersion = [.. sealedData];
        otherVersion[0] = 9;

        SecretBoxException[] failures =
        [
            Assert.Throws<SecretBoxException>(() => box.Open(changed, Camera)),
            Assert.Throws<SecretBoxException>(() => box.Open([1, 2, 3], Camera)),
            Assert.Throws<SecretBoxException>(() => box.Open(otherVersion, Camera)),
            Assert.Throws<SecretBoxException>(() => box.Open(sealedData, Encoding.UTF8.GetBytes("yard"))),
            Assert.Throws<SecretBoxException>(() => new SecretBox(new byte[32]).Open(sealedData, Camera)),
        ];

        Assert.All(failures, failure =>
        {
            Assert.Equal(failures[0].Message, failure.Message);
            Assert.Null(failure.InnerException);
        });
    }

    [Fact]
    public void The_box_keeps_its_own_copy_of_the_key_and_does_not_print_it()
    {
        byte[] key = [.. Key];
        var box = new SecretBox(key);
        byte[] sealedData = box.Seal(Secret, Camera);

        Array.Clear(key);

        Assert.Equal(Secret, box.Open(sealedData, Camera));
        Assert.Equal(typeof(SecretBox).FullName, box.ToString());
    }
}
