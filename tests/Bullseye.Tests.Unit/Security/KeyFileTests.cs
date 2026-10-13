using Bullseye.Security;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Security;

public sealed class KeyFileTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void A_key_is_made_once_and_read_back_the_same()
    {
        string path = Path.Combine(_directory.Path, "keys", "control.key");

        byte[] first = KeyFile.LoadOrCreate(path);
        byte[] second = KeyFile.LoadOrCreate(path);

        Assert.Equal(32, first.Length);
        Assert.Equal(first, second);
        Assert.NotEqual(new byte[32], first);
    }

    [Fact]
    public void Two_key_files_hold_different_keys()
    {
        Assert.NotEqual(
            KeyFile.LoadOrCreate(Path.Combine(_directory.Path, "a.key")),
            KeyFile.LoadOrCreate(Path.Combine(_directory.Path, "b.key")));
    }

    [Fact]
    public void A_key_file_of_the_wrong_length_is_refused_and_left_alone()
    {
        string path = Path.Combine(_directory.Path, "short.key");
        File.WriteAllBytes(path, [1, 2, 3]);

        Assert.Throws<InvalidDataException>(() => KeyFile.LoadOrCreate(path));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
    }

    [Fact]
    public void An_empty_key_file_and_one_that_is_too_long_are_refused_and_left_alone()
    {
        string empty = Path.Combine(_directory.Path, "empty.key");
        string tooLong = Path.Combine(_directory.Path, "long.key");
        File.WriteAllBytes(empty, []);
        File.WriteAllBytes(tooLong, new byte[33]);

        Assert.Throws<InvalidDataException>(() => KeyFile.LoadOrCreate(empty));
        Assert.Throws<InvalidDataException>(() => KeyFile.LoadOrCreate(tooLong));
        Assert.Empty(File.ReadAllBytes(empty));
        Assert.Equal(33, File.ReadAllBytes(tooLong).Length);
    }

    [Fact]
    public void The_refusal_names_the_file_and_the_lengths_but_shows_nothing_of_what_the_file_holds()
    {
        string path = Path.Combine(_directory.Path, "short.key");
        File.WriteAllBytes(path, "SECRET-KEY"u8.ToArray());

        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => KeyFile.LoadOrCreate(path));

        Assert.Contains("short.key", refused.Message, StringComparison.Ordinal);
        Assert.Contains("10", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToHexString("SECRET"u8), refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToBase64String("SECRET"u8), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_shorter_than_16_bytes_is_never_made()
    {
        string path = Path.Combine(_directory.Path, "tiny.key");

        Assert.Throws<ArgumentOutOfRangeException>(() => KeyFile.LoadOrCreate(path, 15));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_key_of_another_length_can_be_asked_for()
    {
        Assert.Equal(64, KeyFile.LoadOrCreate(Path.Combine(_directory.Path, "wide.key"), 64).Length);
    }

    [Fact]
    public void Many_starts_at_once_agree_on_one_key_and_leave_nothing_else_behind()
    {
        string path = Path.Combine(_directory.Path, "raced", "media-ticket.key");
        byte[][] keys = new byte[16][];

        Parallel.For(0, keys.Length, new ParallelOptions { MaxDegreeOfParallelism = keys.Length }, i => keys[i] = KeyFile.LoadOrCreate(path));

        Assert.All(keys, key => Assert.Equal(keys[0], key));
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void On_unix_only_the_owner_may_read_the_key()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.Combine(_directory.Path, "owner.key");
        KeyFile.LoadOrCreate(path);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }
}
