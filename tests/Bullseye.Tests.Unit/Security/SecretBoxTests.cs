using System.Security.Cryptography;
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
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);

        Assert.Equal(Secret, box.Open(box.Seal(Secret, Camera), Camera));
    }

    [Fact]
    public void Sealing_the_same_secret_twice_gives_different_bytes_and_neither_shows_it()
    {
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);

        byte[] first = box.Seal(Secret, Camera);
        byte[] second = box.Seal(Secret, Camera);

        Assert.NotEqual(first, second);
        Assert.DoesNotContain("sim-password", Encoding.Latin1.GetString(first), StringComparison.Ordinal);
    }

    [Fact]
    public void A_secret_sealed_for_one_camera_does_not_open_for_another()
    {
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);

        Assert.Throws<SecretBoxException>(() => box.Open(box.Seal(Secret, Camera), Encoding.UTF8.GetBytes("yard")));
    }

    [Fact]
    public void A_changed_byte_a_short_input_and_another_key_all_fail_the_same_way()
    {
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);
        byte[] sealedData = box.Seal(Secret, Camera);
        byte[] changed = [.. sealedData];
        changed[^1] ^= 1;

        Assert.Throws<SecretBoxException>(() => box.Open(changed, Camera));
        Assert.Throws<SecretBoxException>(() => box.Open([1, 2, 3], Camera));
        Assert.Throws<SecretBoxException>(() => new SecretBox(new byte[32], SecretPurposes.CameraCredential).Open(sealedData, Camera));
    }

    [Fact]
    public void A_key_that_is_not_32_bytes_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new SecretBox(new byte[16], SecretPurposes.CameraCredential));
        Assert.Throws<ArgumentException>(() => new SecretBox(new byte[24], SecretPurposes.CameraCredential));
        Assert.Throws<ArgumentException>(() => new SecretBox(new byte[33], SecretPurposes.CameraCredential));
        Assert.Throws<ArgumentException>(() => new SecretBox([], SecretPurposes.CameraCredential));
    }

    /// <summary>
    /// Test Case 16 of "The Galois/Counter Mode of Operation (GCM)" by McGrew and Viega: a 256-bit key,
    /// a 96-bit nonce, associated data and a 128-bit tag, given to the platform's cipher with the
    /// parameters the box uses. The box itself cannot take the vector: it puts its own version and
    /// purpose in front of the associated data, and the vector's associated data is fixed.
    /// </summary>
    [Fact]
    public void The_platforms_cipher_with_the_boxs_parameters_gives_the_standard_vector()
    {
        byte[] key = Convert.FromHexString("feffe9928665731c6d6a8f9467308308feffe9928665731c6d6a8f9467308308");
        byte[] nonce = Convert.FromHexString("cafebabefacedbaddecaf888");
        byte[] plaintext = Convert.FromHexString("d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39");
        byte[] associated = Convert.FromHexString("feedfacedeadbeeffeedfacedeadbeefabaddad2");
        byte[] ciphertext = Convert.FromHexString("522dc1f099567d07f47f37a32a84427d643a8cdcbfe5c0c97598a2bd2555d1aa8cb08e48590dbb3da7b08b1056828838c5f61e6393ba7a0abcc9f662");
        byte[] tag = Convert.FromHexString("76fc6ece0f4e1768cddf8853bb2d551b");
        byte[] sealedBytes = new byte[plaintext.Length];
        byte[] madeTag = new byte[16];
        byte[] opened = new byte[plaintext.Length];

        using var aes = new AesGcm(key, tagSizeInBytes: 16);
        aes.Encrypt(nonce, plaintext, sealedBytes, madeTag, associated);
        aes.Decrypt(nonce, ciphertext, tag, opened, associated);

        Assert.Equal(ciphertext, sealedBytes);
        Assert.Equal(tag, madeTag);
        Assert.Equal(plaintext, opened);
    }

    /// <summary>
    /// Sealed bytes worked out outside this code base with the AESGCM class of Python's cryptography
    /// package: key bytes 1 to 32, nonce a0 to ab, plaintext "sim-password", and as associated data
    /// 01, the length of the purpose in one byte, the purpose, then "gate". Laid out as version,
    /// nonce, tag, ciphertext. This pins the cipher, the layout and what is authenticated.
    /// </summary>
    [Theory]
    [InlineData("camera-credential", "01a0a1a2a3a4a5a6a7a8a9aaabb037a77b297fc8344015abb32707b5d8cab8504b8dd429770861d00f")]
    [InlineData("applied-configuration", "01a0a1a2a3a4a5a6a7a8a9aaab87c7dd26fde035af1141d0fde9c7033fcab8504b8dd429770861d00f")]
    public void Bytes_sealed_elsewhere_to_the_written_format_open_to_the_secret(string purpose, string sealedHex)
    {
        Assert.Equal(Secret, new SecretBox(Key, purpose).Open(Convert.FromHexString(sealedHex), Camera));
    }

    /// <summary>
    /// The labels are part of what every seal authenticates. A change to one of them makes all that was
    /// sealed under it unreadable, so this test fails when one is changed, and is meant to.
    /// </summary>
    [Fact]
    public void The_named_purposes_are_the_labels_sealed_data_was_made_with()
    {
        Assert.Equal("camera-credential", SecretPurposes.CameraCredential);
        Assert.Equal("applied-configuration", SecretPurposes.AppliedConfiguration);
        Assert.Equal("plain-http-cookie", SecretPurposes.PlainHttpCookie);
        Assert.Equal("event-cursor", SecretPurposes.EventCursor);

        Assert.Equal(Secret, new SecretBox(Key, SecretPurposes.CameraCredential).Open(
            Convert.FromHexString("01a0a1a2a3a4a5a6a7a8a9aaabb037a77b297fc8344015abb32707b5d8cab8504b8dd429770861d00f"), Camera));
        Assert.Equal(Secret, new SecretBox(Key, SecretPurposes.AppliedConfiguration).Open(
            Convert.FromHexString("01a0a1a2a3a4a5a6a7a8a9aaab87c7dd26fde035af1141d0fde9c7033fcab8504b8dd429770861d00f"), Camera));
    }

    [Fact]
    public void What_is_sealed_for_one_named_purpose_does_not_open_for_the_other()
    {
        byte[] sealedData = new SecretBox(Key, SecretPurposes.CameraCredential).Seal(Secret, Camera);

        Assert.Throws<SecretBoxException>(() => new SecretBox(Key, SecretPurposes.AppliedConfiguration).Open(sealedData, Camera));
    }

    [Fact]
    public void A_box_cannot_be_made_without_naming_a_purpose()
    {
        Assert.All(
            typeof(SecretBox).GetConstructors(),
            constructor => Assert.Contains(constructor.GetParameters(), parameter => parameter.Name == "purpose"));
        Assert.Throws<ArgumentException>(() => new SecretBox(Key, string.Empty));
    }

    [Theory]
    [InlineData("camera-credential")]
    [InlineData("p")]
    [InlineData("настройки")]
    public void What_the_box_seals_opens_with_the_platforms_cipher_given_the_written_format(string purpose)
    {
        byte[] label = Encoding.UTF8.GetBytes(purpose);
        byte[] sealedData = new SecretBox(Key, purpose).Seal(Secret, Camera);
        byte[] opened = new byte[sealedData.Length - HeaderLength];

        using var aes = new AesGcm(Key, tagSizeInBytes: 16);
        aes.Decrypt(sealedData.AsSpan(1, 12), sealedData.AsSpan(HeaderLength), sealedData.AsSpan(13, 16), opened, [1, (byte)label.Length, .. label, .. Camera]);

        Assert.Equal(Secret, opened);
    }

    [Fact]
    public void A_secret_sealed_for_one_purpose_does_not_open_for_another()
    {
        byte[] sealedData = new SecretBox(Key, "camera-credential").Seal(Secret, Camera);

        Assert.Equal(Secret, new SecretBox(Key, "camera-credential").Open(sealedData, Camera));
        Assert.Throws<SecretBoxException>(() => new SecretBox(Key, "applied-configuration").Open(sealedData, Camera));
        Assert.Throws<SecretBoxException>(() => new SecretBox(Key, "camera-credentia").Open(sealedData, Camera));
        Assert.Throws<SecretBoxException>(() => new SecretBox(Key, "Camera-credential").Open(sealedData, Camera));
    }

    [Fact]
    public void Where_the_purpose_ends_and_the_associated_data_begins_cannot_be_moved()
    {
        byte[] sealedData = new SecretBox(Key, "ab").Seal(Secret, "c"u8);

        Assert.Equal(Secret, new SecretBox(Key, "ab").Open(sealedData, "c"u8));
        Assert.Throws<SecretBoxException>(() => new SecretBox(Key, "a").Open(sealedData, "bc"u8));
        Assert.Throws<SecretBoxException>(() => new SecretBox(Key, "abc").Open(sealedData, []));
        Assert.Throws<SecretBoxException>(() => new SecretBox(Key, "abc").Open(sealedData, "c"u8));
    }

    [Fact]
    public void The_version_is_part_of_what_is_authenticated()
    {
        // The same secret sealed with the platform's cipher directly, once with the version in the associated data and once without.
        byte[] nonce = Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaab");
        byte[] with = new byte[HeaderLength + Secret.Length];
        byte[] without = new byte[HeaderLength + Secret.Length];
        with[0] = without[0] = 1;
        nonce.CopyTo(with, 1);
        nonce.CopyTo(without, 1);

        using var aes = new AesGcm(Key, tagSizeInBytes: 16);
        aes.Encrypt(nonce, Secret, with.AsSpan(HeaderLength), with.AsSpan(13, 16), [1, 1, (byte)'p', .. Camera]);
        aes.Encrypt(nonce, Secret, without.AsSpan(HeaderLength), without.AsSpan(13, 16), [1, (byte)'p', .. Camera]);

        Assert.Equal(Secret, new SecretBox(Key, "p").Open(with, Camera));
        Assert.Throws<SecretBoxException>(() => new SecretBox(Key, "p").Open(without, Camera));
    }

    [Fact]
    public void A_purpose_that_is_missing_too_long_or_not_text_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => new SecretBox(Key, null!));
        Assert.Throws<ArgumentException>(() => new SecretBox(Key, string.Empty));
        Assert.Throws<ArgumentException>(() => new SecretBox(Key, new string('p', 256)));
        Assert.Throws<ArgumentException>(() => new SecretBox(Key, new string('п', 128)));
        Assert.ThrowsAny<ArgumentException>(() => new SecretBox(Key, "half" + (char)0xD800));

        byte[] sealedData = new SecretBox(Key, new string('p', 255)).Seal(Secret, Camera);
        Assert.Equal(Secret, new SecretBox(Key, new string('p', 255)).Open(sealedData, Camera));
    }

    [Fact]
    public void Associated_data_far_longer_than_a_camera_id_seals_and_opens()
    {
        var box = new SecretBox(Key, "camera-credential");
        byte[] associated = new byte[10_000];
        associated[9_999] = 1;

        byte[] sealedData = box.Seal(Secret, associated);

        Assert.Equal(Secret, box.Open(sealedData, associated));
        associated[9_999] = 2;
        Assert.Throws<SecretBoxException>(() => box.Open(sealedData, associated));
    }

    [Fact]
    public void The_sealed_bytes_are_the_secret_and_29_more_starting_with_the_version()
    {
        byte[] sealedData = new SecretBox(Key, SecretPurposes.CameraCredential).Seal(Secret, Camera);

        Assert.Equal(HeaderLength + Secret.Length, sealedData.Length);
        Assert.Equal(1, sealedData[0]);
    }

    [Fact]
    public void A_thousand_seals_use_a_thousand_different_nonces()
    {
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);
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
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);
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
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);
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
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);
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
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);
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
        byte[] sealedData = new SecretBox(Key, SecretPurposes.CameraCredential).Seal(Secret, Camera);
        byte[] other = [.. Key];
        other[31] ^= 0x80;

        Assert.Throws<SecretBoxException>(() => new SecretBox(other, SecretPurposes.CameraCredential).Open(sealedData, Camera));
    }

    [Fact]
    public void An_empty_secret_and_empty_associated_data_seal_and_open()
    {
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);

        byte[] sealedData = box.Seal([], []);

        Assert.Equal(HeaderLength, sealedData.Length);
        Assert.Empty(box.Open(sealedData, []));
        Assert.Throws<SecretBoxException>(() => box.Open(sealedData, Camera));
    }

    [Fact]
    public void Every_failure_says_the_same_and_names_no_cause()
    {
        var box = new SecretBox(Key, SecretPurposes.CameraCredential);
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
            Assert.Throws<SecretBoxException>(() => new SecretBox(new byte[32], SecretPurposes.CameraCredential).Open(sealedData, Camera)),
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
        var box = new SecretBox(key, SecretPurposes.CameraCredential);
        byte[] sealedData = box.Seal(Secret, Camera);

        Array.Clear(key);

        Assert.Equal(Secret, box.Open(sealedData, Camera));
        Assert.Equal(typeof(SecretBox).FullName, box.ToString());
    }
}
