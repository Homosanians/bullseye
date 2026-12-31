using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Security;

public sealed class KeyFileTests : IDisposable
{
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OpenFile = OwnerOnlyFile | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode OpenDirectory = OwnerOnlyDirectory | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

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
    public void A_file_that_is_no_key_is_set_aside_as_it_was_and_replaced_when_that_is_asked_for()
    {
        string path = Path.Combine(_directory.Path, "damaged.key");
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        string stamp = $"{path}.unusable-{time.GetUtcNow().ToUnixTimeMilliseconds()}";
        var made = new List<byte[]>();
        foreach (byte[] damaged in new byte[][] { [1, 2, 3], [] })
        {
            File.WriteAllBytes(path, damaged);

            (byte[] key, string? aside) = KeyFile.LoadOrReplace(path, time);

            // Two of one moment stand side by side: what was set aside is never written over.
            Assert.Equal(made.Count == 0 ? stamp : stamp + "-2", aside);
            Assert.Equal(damaged, File.ReadAllBytes(aside!));
            Assert.Equal(32, key.Length);
            Assert.Equal(key, File.ReadAllBytes(path));
            made.Add(key);
        }

        Assert.Equal([1, 2, 3], File.ReadAllBytes(stamp));
        Assert.NotEqual(made[0], made[1]);
    }

    [Fact]
    public void Where_a_damaged_key_was_set_aside_to_is_told_though_the_new_file_cannot_be_read()
    {
        string path = Path.Combine(_directory.Path, "once.key");
        File.WriteAllBytes(path, [1, 2, 3]);
        int reads = 0;

        (byte[] key, string? aside) = KeyFile.LoadOrReplace(path, new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)), 32, (file, length) =>
            ++reads == 1 ? KeyFile.LoadOrCreate(file, length) : throw new IOException("Made up."));

        Assert.Equal([1, 2, 3], File.ReadAllBytes(Assert.IsType<string>(aside)));
        Assert.Equal(File.ReadAllBytes(path), key);
    }

    [Fact]
    public void A_file_that_holds_a_key_or_is_not_there_yet_is_never_set_aside()
    {
        string path = Path.Combine(_directory.Path, "good.key");
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));

        (byte[] made, string? first) = KeyFile.LoadOrReplace(path, time);
        (byte[] read, string? second) = KeyFile.LoadOrReplace(path, time);

        Assert.Equal((null, null), (first, second));
        Assert.Equal(made, read);
        Assert.Empty(Directory.GetFiles(_directory.Path, "*.unusable-*"));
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

    /// <summary>
    /// Each caller opens the lock file for itself, and the operating system refuses the second open
    /// whether it comes from this process or another, so callers in one process meet the same lock
    /// that separate processes would. The test depends on the lock on every platform: without it a
    /// second maker's move fails on Windows, and on Unix it would replace the first one's key.
    /// </summary>
    [Fact]
    public async Task Many_starts_at_once_agree_on_one_key_and_leave_only_the_key_and_its_lock()
    {
        for (int round = 0; round < 5; round++)
        {
            string path = Path.Combine(_directory.Path, "raced-" + round, "media-ticket.key");
            byte[][] keys = new byte[16][];

            await Starters.AtOnceAsync(keys.Length, i => keys[i] = KeyFile.LoadOrCreate(path));

            Assert.All(keys, key => Assert.Equal(keys[0], key));
            Assert.Equal(keys[0], File.ReadAllBytes(path));
            Assert.Equal([path, path + ".lock"], Directory.GetFiles(Path.GetDirectoryName(path)!).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task Of_many_makers_at_once_one_makes_the_file_and_the_others_do_not_even_try()
    {
        string path = Path.Combine(_directory.Path, "once", "identity.bin");
        int made = 0;
        int wrote = 0;

        await Starters.AtOnceAsync(16, i =>
        {
            bool mine = KeyFile.CreateOnce(path, () =>
            {
                Interlocked.Increment(ref made);
                return [(byte)i, 1, 2, 3];
            });
            if (mine)
            {
                Interlocked.Increment(ref wrote);
            }
        });

        Assert.Equal(1, made);
        Assert.Equal(1, wrote);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path)[1..]);
    }

    [Fact]
    public void A_file_that_is_there_is_not_made_again_and_not_touched()
    {
        string path = Path.Combine(_directory.Path, "there.key");
        File.WriteAllBytes(path, [7, 7, 7]);

        bool wrote = KeyFile.CreateOnce(path, () => throw new InvalidOperationException("The maker must not be called."));

        Assert.False(wrote);
        Assert.Equal([7, 7, 7], File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".lock"));
    }

    [Fact]
    public void While_another_holds_the_lock_no_key_is_made_and_the_wait_ends_with_an_error_that_names_the_lock()
    {
        string path = Path.Combine(_directory.Path, "held.key");
        bool called = false;

        using (HoldLock(path))
        {
            IOException refused = Assert.Throws<IOException>(() => KeyFile.CreateOnce(
                path,
                () =>
                {
                    called = true;
                    return new byte[32];
                },
                lockAttempts: 3));

            Assert.Contains("held.key.lock", refused.Message, StringComparison.Ordinal);
            Assert.False(called);
            Assert.False(File.Exists(path));
        }

        Assert.Equal(32, KeyFile.LoadOrCreate(path).Length);
    }

    /// <summary>
    /// A directory where the lock file should be cannot be opened as a file, and waiting will not change
    /// that. On Windows the refusal is "access denied"; on Linux it is an I/O error that is not "taken by another".
    /// </summary>
    [Fact]
    public void A_lock_file_that_cannot_be_opened_fails_at_once_and_says_what_failed()
    {
        string path = Path.Combine(_directory.Path, "blocked.key");
        Directory.CreateDirectory(path + ".lock");
        bool called = false;
        long started = Environment.TickCount64;

        Exception failed = Assert.ThrowsAny<Exception>(() => KeyFile.CreateOnce(path, () =>
        {
            called = true;
            return new byte[32];
        }));

        // Had it been taken for a lock held by another, it would have been tried for half a minute.
        Assert.InRange(Environment.TickCount64 - started, 0, 5_000);
        Assert.True(failed is IOException or UnauthorizedAccessException, failed.GetType().FullName);
        Assert.Contains("blocked.key.lock", failed.Message, StringComparison.Ordinal);
        Assert.Contains("could not be opened", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("stayed taken", failed.Message, StringComparison.Ordinal);
        Assert.NotNull(failed.InnerException);
        Assert.False(called);
        Assert.False(File.Exists(path));
    }

    /// <summary>
    /// Runs on Unix only, and not as root, who may write anywhere: on Windows a read-only directory
    /// still takes new files, so there is nothing to refuse.
    /// </summary>
    [Fact]
    public void On_unix_a_key_directory_that_cannot_be_written_to_fails_at_once_and_says_what_failed()
    {
        string keys = Path.Combine(_directory.Path, "read-only");
        string path = Path.Combine(keys, "control.key");
        Directory.CreateDirectory(keys);
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        File.SetUnixFileMode(keys, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            long started = Environment.TickCount64;

            UnauthorizedAccessException failed = Assert.Throws<UnauthorizedAccessException>(() => KeyFile.LoadOrCreate(path));

            Assert.InRange(Environment.TickCount64 - started, 0, 5_000);
            Assert.Contains("control.key.lock", failed.Message, StringComparison.Ordinal);
            Assert.Contains("could not be opened", failed.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(keys));
        }
        finally
        {
            File.SetUnixFileMode(keys, OwnerOnlyDirectory);
        }
    }

    [Fact]
    public void A_key_directory_that_cannot_be_made_fails_at_once()
    {
        string notADirectory = Path.Combine(_directory.Path, "file");
        File.WriteAllBytes(notADirectory, [1]);
        long started = Environment.TickCount64;

        Assert.ThrowsAny<IOException>(() => KeyFile.LoadOrCreate(Path.Combine(notADirectory, "control.key")));

        Assert.InRange(Environment.TickCount64 - started, 0, 5_000);
        Assert.Equal([1], File.ReadAllBytes(notADirectory));
    }

    [Fact]
    public async Task A_starter_that_waits_for_the_lock_gets_the_key_the_holder_made()
    {
        string path = Path.Combine(_directory.Path, "waited.key");
        byte[] winner = [.. Enumerable.Range(100, 32).Select(i => (byte)i)];
        Task<byte[]> waiting;

        using (HoldLock(path))
        {
            waiting = Task.Run(() => KeyFile.LoadOrCreate(path));

            // The waiter is given time to meet the lock; whether it has or not, it must come back with the winner's key.
            // The key appears whole, as it does when a holder moves it into place.
            await Task.Delay(200);
            string elsewhere = Path.Combine(_directory.Path, "elsewhere");
            File.WriteAllBytes(elsewhere, winner);
            File.Move(elsewhere, path);
        }

        Assert.Equal(winner, await waiting);
    }

    [Fact]
    public void A_key_that_is_there_is_read_without_the_lock()
    {
        string path = Path.Combine(_directory.Path, "read.key");
        byte[] key = KeyFile.LoadOrCreate(path);

        using (HoldLock(path))
        {
            Assert.Equal(key, KeyFile.LoadOrCreate(path));
        }
    }

    [Fact]
    public void A_lock_file_left_by_a_starter_that_died_is_in_nobodys_way()
    {
        string path = Path.Combine(_directory.Path, "stale.key");
        File.WriteAllBytes(path + ".lock", []);

        Assert.Equal(32, KeyFile.LoadOrCreate(path).Length);
        Assert.True(File.Exists(path + ".lock"));
    }

    [Fact]
    public void What_a_start_that_died_half_way_left_under_another_name_is_removed_and_nothing_else_is()
    {
        string path = Path.Combine(_directory.Path, "control.key");
        string leftover = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string[] others = [Path.Combine(_directory.Path, "media.key." + Guid.NewGuid().ToString("N") + ".tmp"), path + ".bak", Path.Combine(_directory.Path, "control.tmp")];
        File.WriteAllBytes(leftover, new byte[32]);
        foreach (string other in others)
        {
            File.WriteAllBytes(other, [1]);
        }

        byte[] key = KeyFile.LoadOrCreate(path);

        Assert.False(File.Exists(leftover));
        Assert.All(others, other => Assert.True(File.Exists(other)));
        Assert.NotEqual(new byte[32], key);
    }

    [Fact]
    public void A_maker_that_fails_leaves_no_file_and_does_not_keep_the_lock()
    {
        string path = Path.Combine(_directory.Path, "failed.key");

        Assert.Throws<InvalidOperationException>(() => KeyFile.CreateOnce(path, () => throw new InvalidOperationException("No bytes today.")));

        Assert.Equal([path + ".lock"], Directory.GetFiles(_directory.Path));
        Assert.True(KeyFile.CreateOnce(path, () => [1, 2, 3], lockAttempts: 1));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
    }

    [Fact]
    public void What_the_maker_gave_is_wiped_once_it_is_written()
    {
        string path = Path.Combine(_directory.Path, "wiped.key");
        byte[] given = [9, 9, 9, 9];

        KeyFile.CreateOnce(path, () => given);

        Assert.Equal(new byte[4], given);
        Assert.Equal([9, 9, 9, 9], File.ReadAllBytes(path));
    }

    /// <summary>The assertions after the first block run on Unix only: Windows has no file modes.</summary>
    [Fact]
    public void On_unix_only_the_owner_may_read_the_key()
    {
        string path = Path.Combine(_directory.Path, "owner.key");
        KeyFile.LoadOrCreate(path);

        if (OperatingSystem.IsWindows())
        {
            Assert.False(KeyFile.IsOpenToOthers(path));
            return;
        }

        Assert.Equal(OwnerOnlyFile, File.GetUnixFileMode(path));
        Assert.False(KeyFile.IsOpenToOthers(path));
    }

    /// <summary>The assertions after the first block run on Unix only.</summary>
    [Fact]
    public void On_unix_only_the_owner_may_open_the_lock_file()
    {
        string path = Path.Combine(_directory.Path, "locked.key");
        KeyFile.LoadOrCreate(path);

        if (OperatingSystem.IsWindows())
        {
            Assert.False(KeyFile.IsOpenToOthers(path + ".lock"));
            return;
        }

        Assert.Equal(OwnerOnlyFile, File.GetUnixFileMode(path + ".lock"));
    }

    /// <summary>The assertions after the first block run on Unix only.</summary>
    [Fact]
    public void On_unix_a_key_directory_that_is_made_is_for_its_owner_only_and_the_one_above_it_is_not_narrowed()
    {
        string above = Path.Combine(_directory.Path, "data");
        string keys = Path.Combine(above, "keys");
        KeyFile.LoadOrCreate(Path.Combine(keys, "control.key"));

        if (OperatingSystem.IsWindows())
        {
            Assert.False(KeyFile.IsOpenToOthers(keys));
            return;
        }

        Assert.Equal(OwnerOnlyDirectory, File.GetUnixFileMode(keys));
        Assert.False(KeyFile.IsOpenToOthers(keys));

        // The directory above was made on the way with the mode any directory gets; set aside the umask, which may narrow it.
        Assert.Equal(File.GetUnixFileMode(_directory.Path), File.GetUnixFileMode(above));
    }

    /// <summary>The assertions after the first block run on Unix only.</summary>
    [Fact]
    public void On_unix_a_key_and_a_directory_that_are_open_to_others_are_used_as_they_are_and_told_of()
    {
        string keys = Path.Combine(_directory.Path, "mounted");
        string path = Path.Combine(keys, "control.key");
        Directory.CreateDirectory(keys);
        File.WriteAllBytes(path, new byte[32]);

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(new byte[32], KeyFile.LoadOrCreate(path));
            Assert.False(KeyFile.IsOpenToOthers(path));
            Assert.False(KeyFile.IsOpenToOthers(keys));
            return;
        }

        File.SetUnixFileMode(keys, OpenDirectory);
        File.SetUnixFileMode(path, OpenFile);

        Assert.Equal(new byte[32], KeyFile.LoadOrCreate(path));
        KeyFile.LoadOrCreate(Path.Combine(keys, "second.key"));

        Assert.True(KeyFile.IsOpenToOthers(path));
        Assert.True(KeyFile.IsOpenToOthers(keys));
        Assert.Equal(OpenFile, File.GetUnixFileMode(path));
        Assert.Equal(OpenDirectory, File.GetUnixFileMode(keys));
        Assert.False(KeyFile.IsOpenToOthers(Path.Combine(keys, "second.key")));
    }

    /// <summary>The assertions after the first block run on Unix only.</summary>
    [Theory]
    [InlineData(UnixFileMode.GroupRead)]
    [InlineData(UnixFileMode.GroupWrite)]
    [InlineData(UnixFileMode.GroupExecute)]
    [InlineData(UnixFileMode.OtherRead)]
    [InlineData(UnixFileMode.OtherWrite)]
    [InlineData(UnixFileMode.OtherExecute)]
    public void On_unix_any_right_of_anyone_but_the_owner_counts_as_open(UnixFileMode right)
    {
        string path = Path.Combine(_directory.Path, "one-right.key");
        KeyFile.LoadOrCreate(path);

        if (OperatingSystem.IsWindows())
        {
            Assert.False(KeyFile.IsOpenToOthers(path));
            return;
        }

        File.SetUnixFileMode(path, OwnerOnlyFile | right);

        Assert.True(KeyFile.IsOpenToOthers(path));
    }

    [Fact]
    public void A_file_that_is_stale_when_looked_at_under_the_lock_is_replaced_and_a_fresh_one_is_not()
    {
        string path = Path.Combine(_directory.Path, "renewed", "tls.pfx");
        KeyFile.CreateOnce(path, () => [1]);
        byte[]? seen = null;

        bool replaced = KeyFile.ReplaceWhenStale(path, current => (seen = [.. current])[0] == 1, () => [2, 2]);
        bool again = KeyFile.ReplaceWhenStale(path, current => current[0] == 1, () => throw new InvalidOperationException("The maker must not be called."));

        Assert.True(replaced);
        Assert.False(again);
        Assert.Equal([1], seen);
        Assert.Equal([2, 2], File.ReadAllBytes(path));
        Assert.Equal([path, path + ".lock"], Directory.GetFiles(Path.GetDirectoryName(path)!).Order(StringComparer.Ordinal));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(OwnerOnlyFile, File.GetUnixFileMode(path));
        }
    }

    [Fact]
    public void A_file_that_is_not_there_is_made_by_the_replacing_call()
    {
        string path = Path.Combine(_directory.Path, "absent.pfx");

        Assert.True(KeyFile.ReplaceWhenStale(path, _ => throw new InvalidOperationException("Nothing to look at."), () => [3]));
        Assert.Equal([3], File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Of_many_renewers_at_once_one_replaces_the_file_and_the_others_find_it_fresh()
    {
        string path = Path.Combine(_directory.Path, "raced-renewal", "tls.pfx");
        KeyFile.CreateOnce(path, () => [0]);
        int made = 0;

        await Starters.AtOnceAsync(16, i => KeyFile.ReplaceWhenStale(path, current => current[0] == 0, () =>
        {
            Interlocked.Increment(ref made);
            return [(byte)(i + 1)];
        }));

        Assert.Equal(1, made);
        Assert.NotEqual(0, File.ReadAllBytes(path)[0]);
    }

    [Fact]
    public void While_another_holds_the_lock_nothing_is_replaced_and_the_error_names_the_lock()
    {
        string path = Path.Combine(_directory.Path, "held.pfx");
        File.WriteAllBytes(path, [1]);

        using (HoldLock(path))
        {
            IOException refused = Assert.Throws<IOException>(() => KeyFile.ReplaceWhenStale(path, _ => true, () => [2], lockAttempts: 3));

            Assert.Contains("held.pfx.lock", refused.Message, StringComparison.Ordinal);
        }

        Assert.Equal([1], File.ReadAllBytes(path));
    }

    [Fact]
    public void What_the_replacing_maker_gave_and_what_was_read_are_wiped()
    {
        string path = Path.Combine(_directory.Path, "wiped.pfx");
        File.WriteAllBytes(path, [5, 5]);
        byte[] given = [9, 9];
        byte[]? read = null;

        KeyFile.ReplaceWhenStale(path, current => (read = current) is not null, () => given);

        Assert.Equal(new byte[2], given);
        Assert.Equal(new byte[2], read);
        Assert.Equal([9, 9], File.ReadAllBytes(path));
    }

    /// <summary>Holds the lock beside <paramref name="path"/> the way another starter would.</summary>
    private static FileStream HoldLock(string path) =>
        new(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
}
