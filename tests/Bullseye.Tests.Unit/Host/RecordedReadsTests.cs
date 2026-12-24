using System.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Storage;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// Recorded reads over a real volume: segments written by the real fMP4 writer into a <see cref="FileSegmentStore"/>,
/// the index told what the recorder tells it (the growth events' fragment offsets), and the clock in the test's hand.
/// Each GOP is one second of five frames, one fragment, as the recorder cuts them.
/// </summary>
public sealed class RecordedReadsTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 14, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly FileSegmentStore _store;
    private readonly SegmentIndex _index;
    private readonly ManualTimeProvider _time = new(T0.AddHours(1));
    private readonly RecordedReads _reads;

    // The applied configuration as the policy reads it: these cameras are marked for tier-2 reads.
    private CoreConfiguration _configuration = CoreConfiguration.Empty with { Tier2Cameras = new HashSet<string>(["gate", "yard", "porch"], StringComparer.Ordinal) };

    public RecordedReadsTests()
    {
        _store = new FileSegmentStore(Path.Combine(_directory.Path, "volume"));
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, _time, out _, fill: false, verify: false);
        _reads = new RecordedReads(new IndexedRecordings(_index, _store), new Tier2CameraPolicy(() => _configuration), _time);
    }

    public void Dispose()
    {
        _index.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task A_window_starts_at_the_keyframe_before_from()
    {
        using (Segment segment = Begin(T0))
        {
            segment.Gops(0, 10);
            segment.Close();
        }

        Answer answer = await ReadAsync(Window(3.5, 5.5));

        Assert.Equal(string.Empty, answer.Reason);
        Assert.Equal(Times(3, 5.4), answer.Times);
        Assert.True(answer.Units[0].Keyframe);
        Assert.Equal([true, false, false, false, false, true, false, false, false, false, true, false, false], answer.Units.Select(unit => unit.Keyframe));
        Assert.Equal("h264", answer.Batches[0].Codec);
        Assert.Equal(TestStreams.AnnexB(TestStreams.Sps264, TestStreams.Pps264), answer.Batches[0].ParameterSets.ToByteArray());
        Assert.Equal(TestStreams.AnnexB(TestStreams.Slice264(idr: true)), answer.Units[0].AnnexB.ToByteArray());
        Assert.Equal(TestStreams.Delta264(), answer.Units[1].AnnexB.ToByteArray());
        Assert.Single(answer.Batches, batch => batch.End);
        Assert.True(answer.Batches[^1].End);
    }

    [Fact]
    public async Task Without_reported_keyframes_the_moof_headers_find_the_keyframe_before_from()
    {
        using (Segment segment = Begin(T0))
        {
            segment.Gops(0, 10);
            segment.Close();
        }

        var reads = new RecordedReads(new NoKeyframes(new IndexedRecordings(_index, _store)), new Tier2CameraPolicy(() => _configuration), _time);
        Answer answer = await ReadAsync(Window(3.5, 5.5), reads);

        Assert.Equal(string.Empty, answer.Reason);
        Assert.Equal(Times(3, 5.4), answer.Times);
    }

    [Fact]
    public async Task A_window_runs_on_across_segments()
    {
        using (Segment first = Begin(T0))
        {
            first.Gops(0, 4);
            first.Close();
        }

        using (Segment second = Begin(T0.AddSeconds(4)))
        {
            second.Gops(0, 4);
            second.Close();
        }

        Answer answer = await ReadAsync(Window(2.5, 6));

        Assert.Equal(string.Empty, answer.Reason);
        Assert.Equal(Times(2, 5.8), answer.Times);
        Assert.Equal(1, answer.Batches.Count(batch => !batch.ParameterSets.IsEmpty));
    }

    [Fact]
    public async Task The_open_segments_written_fragments_are_read()
    {
        using Segment segment = Begin(T0);
        segment.Gops(0, 4);

        // The writer is in the middle of the next fragment: its half on disk is where the footage ends for now, not a fault.
        segment.HalfOfNextGop(4);
        Answer answer = await ReadAsync(Window(1, 4));

        Assert.Equal(string.Empty, answer.Reason);
        Assert.Equal(Times(1, 3.8), answer.Times);
    }

    [Fact]
    public async Task A_window_past_the_written_end_ends_with_not_written()
    {
        using Segment segment = Begin(T0);
        segment.Gops(0, 4);
        segment.HalfOfNextGop(4);

        Answer answer = await ReadAsync(Window(2, 8));

        Assert.Equal(RecordedReads.NotWritten, answer.Reason);
        Assert.Equal(Times(2, 3.8), answer.Times);
    }

    [Fact]
    public async Task With_wait_ms_a_window_ending_one_second_ahead_streams_the_fragments_as_they_are_written()
    {
        using Segment segment = Begin(T0);
        segment.Gops(0, 4);
        var batches = new List<Wire.RecordedBatch>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Wire.RecordedRead request = Window(3, 5);
        request.WaitMs = 3000;

        Task read = _reads.ReadAsync(
            request,
            batch =>
            {
                lock (batches)
                {
                    batches.Add(batch);
                }

                first.TrySetResult();
                return Task.CompletedTask;
            },
            CancellationToken.None);

        // What is written goes out at once; the read then waits on the clock for the rest.
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await _time.UntilAsync(time => time.ActiveTimers > 0);
        Assert.Equal(Times(3, 3.8), Units(batches).Select(unit => unit.PtsUnixMs));
        Assert.DoesNotContain(batches, batch => batch.End);

        segment.Gops(4, 1);
        _time.Advance(RecordedReads.PollEvery);
        await read.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(Times(3, 4.8), Units(batches).Select(unit => unit.PtsUnixMs));
        Assert.Equal(string.Empty, batches[^1].Reason);
        Assert.True(batches[^1].End);
    }

    [Fact]
    public async Task A_read_is_served_only_within_a_grant_that_covers_its_camera_stream_and_window_and_the_allow_list()
    {
        using (Segment segment = Begin(T0))
        {
            segment.Gops(0, 10);
            segment.Close();
        }

        RecordedReads reads = Granted(out ReadGrantSigner signer);
        string Grant(string camera, string stream, double from, double to, double expiresIn = 120) => signer.Issue(new ReadGrant(
            "g1", ReadGrant.Job, camera, [new ReadGrantWindow(stream, T0.AddSeconds(from), T0.AddSeconds(to))], _time.GetUtcNow().AddSeconds(expiresIn)));

        Assert.Equal(string.Empty, (await GrantedReadAsync(reads, Window(3.5, 5.5), Grant("gate", ReadGrant.Main, 3.5, 5.5))).Reason);
        Assert.Equal(RecordedReads.NotAllowed, (await GrantedReadAsync(reads, Window(3.5, 5.5), null)).Reason);
        Assert.Equal(RecordedReads.NotAllowed, (await GrantedReadAsync(reads, Window(3.5, 5.5), Grant("yard", ReadGrant.Main, 0, 10))).Reason);
        Assert.Equal(RecordedReads.NotAllowed, (await GrantedReadAsync(reads, Window(3.5, 5.5), Grant("gate", ReadGrant.Sub, 0, 10))).Reason);
        Assert.Equal(RecordedReads.NotAllowed, (await GrantedReadAsync(reads, Window(3.5, 6), Grant("gate", ReadGrant.Main, 3.5, 5.5))).Reason);
        Assert.Equal(RecordedReads.NotAllowed, (await GrantedReadAsync(reads, Window(3.5, 5.5), Grant("gate", ReadGrant.Main, 0, 10, expiresIn: -1))).Reason);

        // Signed with another key: refused, whatever it says.
        var stranger = new ReadGrantSigner(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        string forged = stranger.Issue(new ReadGrant("g2", ReadGrant.Job, "gate", [new ReadGrantWindow(ReadGrant.Main, T0, T0.AddSeconds(10))], _time.GetUtcNow().AddMinutes(1)));
        Assert.Equal(RecordedReads.NotAllowed, (await GrantedReadAsync(reads, Window(3.5, 5.5), forged)).Reason);

        // The allow-list stays a second check: a camera taken off tier 2 is refused with a good grant.
        _configuration = _configuration with { Tier2Cameras = new HashSet<string>(["yard"], StringComparer.Ordinal) };
        Assert.Equal(RecordedReads.NotAllowed, (await GrantedReadAsync(reads, Window(3.5, 5.5), Grant("gate", ReadGrant.Main, 3.5, 5.5))).Reason);
    }

    [Fact]
    public async Task A_grant_that_expires_or_a_camera_switched_off_mid_read_ends_the_read_not_allowed()
    {
        using Segment segment = Begin(T0);
        segment.Gops(0, 4);
        RecordedReads reads = Granted(out ReadGrantSigner signer);
        string grant = signer.Issue(new ReadGrant(
            "g1", ReadGrant.Job, "gate", [new ReadGrantWindow(ReadGrant.Main, T0, T0.AddSeconds(30))], _time.GetUtcNow().AddSeconds(2)));
        Wire.RecordedRead request = Window(1, 30);
        request.WaitMs = 10_000;
        var batches = new List<Wire.RecordedBatch>();

        Task read = reads.ReadAsync(request, grant, batch => Add(batches, batch), CancellationToken.None);
        await _time.UntilAsync(time => time.ActiveTimers > 0);
        Assert.NotEmpty(Units(batches));

        // Past the grant's expiry the next poll stops it, though the window is still being written.
        segment.Gops(4, 1);
        _time.Advance(TimeSpan.FromSeconds(3));
        await read.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RecordedReads.NotAllowed, batches[^1].Reason);
        Assert.True(batches[^1].End);

        // The same with the camera taken off tier 2 while the grant is still good.
        string fresh = signer.Issue(new ReadGrant(
            "g2", ReadGrant.Job, "gate", [new ReadGrantWindow(ReadGrant.Main, T0, T0.AddSeconds(30))], _time.GetUtcNow().AddMinutes(2)));
        batches.Clear();
        Task again = reads.ReadAsync(request, fresh, batch => Add(batches, batch), CancellationToken.None);
        await _time.UntilAsync(time => time.ActiveTimers > 0);
        _configuration = _configuration with { Tier2Cameras = new HashSet<string>(StringComparer.Ordinal) };
        _time.Advance(RecordedReads.PollEvery);
        await again.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RecordedReads.NotAllowed, batches[^1].Reason);
    }

    [Fact]
    public void A_grant_signed_before_a_rotation_stays_good_and_one_signed_after_is_read_once_the_keys_are_read_again()
    {
        string keys = Path.Combine(_directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(keys), _time);
        var before = new ReadGrantSigner(ReadGrantKeys.LoadOrCreate(keys));
        ReadGrant grant = new("g1", ReadGrant.Job, "gate", [new ReadGrantWindow(ReadGrant.Main, T0, T0.AddSeconds(10))], _time.GetUtcNow().AddMinutes(1));
        string old = before.Issue(grant);

        ReadGrantKeys.Rotate(keys);
        var after = new ReadGrantSigner(ReadGrantKeys.LoadOrCreate(keys));
        Assert.NotEqual(before.KeyId, after.KeyId);

        Assert.True(verifier.TryRead(old, out _));
        Assert.True(verifier.TryRead(after.Issue(grant), out ReadGrant? read));
        Assert.Equal(grant.Windows, read.Windows);
        Assert.Equal(1, verifier.Reloads);

        // An unknown key id reads the files again at most once per interval.
        string unknown = new ReadGrantSigner(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).Issue(grant);
        Assert.False(verifier.TryRead(unknown, out _));
        Assert.False(verifier.TryRead(unknown, out _));
        Assert.Equal(1, verifier.Reloads);

        // Two rotations later the first key is gone.
        ReadGrantKeys.Rotate(keys);
        ReadGrantKeys.Rotate(keys);
        _time.Advance(ReadGrantVerifier.ReloadInterval);
        var fresh = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(keys), _time);
        Assert.False(fresh.TryRead(old, out _));
    }

    [Fact]
    public void A_grant_has_one_spelling_and_a_changed_byte_is_refused()
    {
        var signer = new ReadGrantSigner(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        string token = signer.Issue(new ReadGrant(
            "g1", ReadGrant.Range, "gate", [new ReadGrantWindow(ReadGrant.Main, T0, T0.AddHours(1)), new ReadGrantWindow(ReadGrant.Sub, T0, T0.AddHours(1))], T0.AddHours(2)));
        Assert.True(signer.TryRead(token, out ReadGrant? read));
        Assert.Equal(ReadGrant.Range, read.Kind);
        Assert.True(read.Covers("gate", ReadGrant.Sub, T0.AddMinutes(5), T0.AddMinutes(6)));
        Assert.False(read.Covers("yard", ReadGrant.Sub, T0.AddMinutes(5), T0.AddMinutes(6)));

        for (int at = 17; at < token.Length; at += 7)
        {
            char changed = token[at] == 'A' ? 'B' : 'A';
            string tampered = string.Concat(token.AsSpan(0, at), changed.ToString(), token.AsSpan(at + 1));
            Assert.False(signer.TryRead(tampered, out _));
        }

        Assert.False(signer.TryRead(token + "=", out _));
        Assert.False(signer.TryRead(null, out _));
        Assert.Throws<ArgumentException>(() => signer.Issue(new ReadGrant("g", ReadGrant.Range, "gate,yard", [new ReadGrantWindow(ReadGrant.Main, T0, T0.AddHours(1))], T0)));
    }

    [Fact]
    public void A_re_index_grant_names_its_cameras_and_covers_those_alone_and_a_replay_grant_one_camera()
    {
        var signer = new ReadGrantSigner(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        ReadGrantWindow[] hour = [new ReadGrantWindow(ReadGrant.Main, T0, T0.AddHours(1))];

        Assert.True(signer.TryRead(signer.Issue(new ReadGrant("g1", ReadGrant.All, "gate,yard", hour, T0.AddHours(2))), out ReadGrant? all));
        Assert.True(all.Covers("gate", ReadGrant.Main, T0, T0.AddMinutes(1)));
        Assert.True(all.Covers("yard", ReadGrant.Main, T0, T0.AddMinutes(1)));
        Assert.False(all.Covers("porch", ReadGrant.Main, T0, T0.AddMinutes(1)));
        Assert.False(all.Covers("gat", ReadGrant.Main, T0, T0.AddMinutes(1)));

        // No grant reads every camera any more, and a list is a re-index's alone.
        Assert.Throws<ArgumentException>(() => signer.Issue(new ReadGrant("g2", ReadGrant.All, ReadGrant.AnyCamera, hour, T0.AddHours(2))));
        Assert.Throws<ArgumentException>(() => signer.Issue(new ReadGrant("g3", ReadGrant.All, "gate,,yard", hour, T0.AddHours(2))));
        Assert.Throws<ArgumentException>(() => signer.Issue(new ReadGrant("g4", ReadGrant.Replay, "gate,yard", hour, T0.AddHours(2))));

        Assert.True(signer.TryRead(signer.Issue(new ReadGrant("g5", ReadGrant.Replay, "gate", hour, T0.AddHours(2))), out ReadGrant? replay));
        Assert.Equal(ReadGrant.Replay, replay.Kind);
        Assert.True(replay.Covers("gate", ReadGrant.Main, T0, T0.AddMinutes(1)));
        Assert.False(replay.Covers("yard", ReadGrant.Main, T0, T0.AddMinutes(1)));
    }

    [Fact]
    public void The_ai_hosts_grant_header_is_the_one_the_media_core_reads()
    {
        Assert.Equal(ReadGrant.Header, Bullseye.Ai.Host.Tier2.RecordedReader.GrantHeader);
    }

    private RecordedReads Granted(out ReadGrantSigner signer)
    {
        string keys = Path.Combine(_directory.Path, "keys");
        Directory.CreateDirectory(keys);
        signer = new ReadGrantSigner(ReadGrantKeys.LoadOrCreate(keys));
        return new RecordedReads(
            new IndexedRecordings(_index, _store),
            new GrantedReadPolicy(new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(keys), _time), new Tier2CameraPolicy(() => _configuration)),
            _time);
    }

    private static async Task<Answer> GrantedReadAsync(RecordedReads reads, Wire.RecordedRead request, string? grant)
    {
        var batches = new List<Wire.RecordedBatch>();
        await reads.ReadAsync(request, grant, batch => Add(batches, batch), CancellationToken.None);
        return new Answer(batches);
    }

    [Fact]
    public async Task Wait_ms_is_bounded_at_ten_seconds()
    {
        using Segment segment = Begin(T0);
        segment.Gops(0, 2);
        Wire.RecordedRead request = Window(1, 30);
        request.WaitMs = 60_000;
        var batches = new List<Wire.RecordedBatch>();

        long started = _time.GetTimestamp();
        Task read = _reads.ReadAsync(request, batch => Add(batches, batch), CancellationToken.None);
        while (!read.IsCompleted)
        {
            await _time.UntilAsync(time => time.ActiveTimers > 0 || read.IsCompleted);
            if (!read.IsCompleted)
            {
                _time.Advance(RecordedReads.PollEvery);
            }
        }

        await read;
        TimeSpan waited = _time.GetElapsedTime(started);
        Assert.InRange(waited, RecordedReads.MaxWait, RecordedReads.MaxWait + RecordedReads.PollEvery);
        Assert.Equal(RecordedReads.NotWritten, batches[^1].Reason);
    }

    [Fact]
    public async Task A_window_whose_footage_was_deleted_ends_with_gone()
    {
        SegmentId old;
        using (Segment segment = Begin(T0))
        {
            segment.Gops(0, 10);
            segment.Close();
            old = segment.Id;
        }

        using (Segment newer = Begin(T0.AddMinutes(10)))
        {
            newer.Gops(0, 4);
            newer.Close();
        }

        // The file went before its row (retention deletes the file, then the row).
        _store.Delete(old);
        Answer fileGone = await ReadAsync(Window(2, 4));

        // The row went too: the window ends before the oldest footage kept.
        _index.Removed([old]);
        Answer rowGone = await ReadAsync(Window(2, 4));

        Assert.Equal((RecordedReads.Gone, 0), (fileGone.Reason, fileGone.Units.Count));
        Assert.Equal((RecordedReads.Gone, 0), (rowGone.Reason, rowGone.Units.Count));
    }

    [Fact]
    public async Task A_window_in_a_gap_ends_with_no_units_and_no_reason()
    {
        using (Segment first = Begin(T0))
        {
            first.Gops(0, 2);
            first.Close();
        }

        using (Segment later = Begin(T0.AddSeconds(30)))
        {
            later.Gops(0, 2);
            later.Close();
        }

        Answer answer = await ReadAsync(Window(10, 20));

        Assert.Equal((string.Empty, 0), (answer.Reason, answer.Units.Count));
    }

    private Task WaitingInBackground(string camera, CancellationToken cancellation)
    {
        Wire.RecordedRead request = Window(0, 30, camera);
        request.WaitMs = 10_000;
        request.Background = true;
        return _reads.ReadAsync(request, _ => Task.CompletedTask, cancellation);
    }

    [Fact]
    public async Task A_background_read_takes_no_place_from_any_other_read()
    {
        using Segment gate = Begin(T0, "gate");
        using Segment yard = Begin(T0, "yard");
        gate.Gops(0, 1);
        yard.Gops(0, 1);
        using var stop = new CancellationTokenSource();
        Task background = WaitingInBackground("gate", stop.Token);
        await _time.UntilAsync(_ => _reads.BackgroundRunning == 1 && _time.ActiveTimers == 1);

        // The same camera's own read, and the box's two, all go as if it were not there.
        Assert.Equal(0, _reads.Running);
        Assert.NotEqual(RecordedReads.Busy, (await ReadAsync(Window(0, 1, "gate"))).Reason);
        Task first = Waiting("gate", stop.Token);
        Task second = Waiting("yard", stop.Token);
        await _time.UntilAsync(_ => _reads.Running == 2);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => background);
        Assert.Equal(0, _reads.BackgroundRunning);
    }

    [Fact]
    public async Task A_second_background_read_answers_busy()
    {
        using Segment gate = Begin(T0, "gate");
        gate.Gops(0, 1);
        using var stop = new CancellationTokenSource();
        Task background = WaitingInBackground("gate", stop.Token);
        await _time.UntilAsync(_ => _reads.BackgroundRunning == 1);
        Wire.RecordedRead another = Window(0, 1, "yard");
        another.Background = true;

        Assert.Equal(RecordedReads.Busy, (await ReadAsync(another)).Reason);

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => background);
    }

    [Fact]
    public async Task A_third_concurrent_read_answers_busy()
    {
        using Segment gate = Begin(T0, "gate");
        using Segment yard = Begin(T0, "yard");
        using Segment porch = Begin(T0, "porch");
        gate.Gops(0, 1);
        yard.Gops(0, 1);
        porch.Gops(0, 1);
        using var stop = new CancellationTokenSource();
        Task first = Waiting("gate", stop.Token);
        await _time.UntilAsync(_ => _reads.Running == 1 && _time.ActiveTimers == 1);
        Answer sameCamera = await ReadAsync(Window(0, 5, "gate"));
        Task second = Waiting("yard", stop.Token);
        await _time.UntilAsync(_ => _reads.Running == 2 && _time.ActiveTimers == 2);
        Answer third = await ReadAsync(Window(0, 5, "porch"));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);

        Assert.Equal((RecordedReads.Busy, 0, 1), (third.Reason, third.Units.Count, third.Batches.Count));
        Assert.Equal(RecordedReads.Busy, sameCamera.Reason);
        Assert.Equal(0, _reads.Running);

        // Once they are done, a read goes on.
        Assert.Equal(string.Empty, (await ReadAsync(Window(0, 1, "porch"))).Reason);
    }

    [Fact]
    public async Task A_request_that_cannot_be_used_is_refused()
    {
        Wire.RecordedRead noRole = Window(0, 1);
        noRole.Role = Wire.StreamRole.Unspecified;
        Wire.RecordedRead backwards = Window(2, 1);

        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(noRole));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(backwards));
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(Window(0, 1, string.Empty)));
    }

    [Fact]
    public async Task The_reads_share_the_rate_and_an_idle_box_reads_its_first_batch_at_once()
    {
        var pace = new RecordedReads.ReadPace(RecordedReads.BytesPerSecond, RecordedReads.MaxBatchBytes, _time);

        Task burst = pace.TakeAsync(RecordedReads.MaxBatchBytes, CancellationToken.None);
        Task second = pace.TakeAsync(RecordedReads.BytesPerSecond, CancellationToken.None);

        Assert.True(burst.IsCompleted);
        Assert.False(second.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(990));
        Assert.False(second.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(10));
        await second.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_read_held_half_way_holds_no_append()
    {
        using Segment gate = Begin(T0, "gate", sliceBytes: 32 * 1024);
        gate.Gops(0, 3);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task read = _reads.ReadAsync(Window(0, 3600, "gate"), batch =>
        {
            reading.TrySetResult();
            return letGo.Task;
        }, CancellationToken.None);
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(30));

        try
        {
            await Task.Run(() => gate.Gops(3, 5)).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(read.IsCompleted);
        }
        finally
        {
            letGo.TrySetResult();
        }

        await read.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Reading_never_blocks_the_writer()
    {
        // Real time and real files: the writer appends a fragment every 20 ms while two reads go over the open segment again and again.
        var reads = new RecordedReads(new IndexedRecordings(_index, _store), new Tier2CameraPolicy(() => _configuration), TimeProvider.System);
        using Segment gate = Begin(T0, "gate", sliceBytes: 32 * 1024);
        using Segment yard = Begin(T0, "yard", sliceBytes: 32 * 1024);
        gate.Gops(0, 1);
        yard.Gops(0, 1);
        using var stop = new CancellationTokenSource();
        long unitsRead = 0;
        async Task ReadLoop(string camera)
        {
            while (!stop.IsCancellationRequested)
            {
                await reads.ReadAsync(Window(0, 3600, camera), batch =>
                {
                    Interlocked.Add(ref unitsRead, batch.Units.Count);
                    return Task.CompletedTask;
                }, CancellationToken.None);
            }
        }

        Task readers = Task.WhenAll(Task.Run(() => ReadLoop("gate")), Task.Run(() => ReadLoop("yard")));
        var appends = new List<TimeSpan>();
        for (int second = 1; second < 120; second++)
        {
            appends.Add(gate.TimedGop(second));
            yard.Gops(second, 1);
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        await stop.CancelAsync();
        await readers.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(Interlocked.Read(ref unitsRead) > 0);

        // The reads go on all the time, so a writer that waits for them is slow again and again. A busy machine may stop any
        // thread for a moment: up to three slow appends of the 119 are its own.
        TimeSpan slow = TimeSpan.FromMilliseconds(250);
        Assert.True(appends.Count(took => took >= slow) <= 3, $"appends took {string.Join(", ", appends.Where(took => took >= slow).Select(took => took.TotalMilliseconds))} ms under reads");
    }

    [Fact]
    public async Task Parameter_sets_are_sent_again_when_the_next_segment_changes_them()
    {
        using (Segment first = Begin(T0))
        {
            first.Gops(0, 2);
            first.Close();
        }

        using (Segment second = Begin(T0.AddSeconds(2), otherSets: true))
        {
            second.Gops(0, 2);
            second.Close();
        }

        Answer answer = await ReadAsync(Window(0, 4));

        Wire.RecordedBatch[] withSets = [.. answer.Batches.Where(batch => !batch.ParameterSets.IsEmpty)];
        Assert.Equal(2, withSets.Length);
        Assert.Equal(TestStreams.AnnexB(TestStreams.Sps264, TestStreams.Pps264), withSets[0].ParameterSets.ToByteArray());
        Assert.Equal(TestStreams.AnnexB(TestStreams.OtherSps264, TestStreams.OtherPps264), withSets[1].ParameterSets.ToByteArray());
        Assert.Equal(T0.AddSeconds(2).ToUnixTimeMilliseconds(), withSets[1].Units[0].PtsUnixMs);
        Assert.Equal(Times(0, 3.8), answer.Times);
    }

    [Fact]
    public async Task A_cancelled_read_frees_its_slot_and_gives_back_the_rate_it_did_not_use()
    {
        using Segment segment = Begin(T0);
        segment.Gops(0, 1);
        using (var stop = new CancellationTokenSource())
        {
            Task waiting = Waiting("gate", stop.Token);
            await _time.UntilAsync(_ => _reads.Running == 1 && _time.ActiveTimers == 1);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }

        Assert.Equal(0, _reads.Running);
        Assert.NotEqual(RecordedReads.Busy, (await ReadAsync(Window(0, 1))).Reason);

        // A read cancelled while it waits on the rate gives its bytes back: the next one waits for the burst's worth only.
        var pace = new RecordedReads.ReadPace(RecordedReads.BytesPerSecond, RecordedReads.MaxBatchBytes, _time);
        await pace.TakeAsync(RecordedReads.MaxBatchBytes, CancellationToken.None);
        using var cancel = new CancellationTokenSource();
        Task held = pace.TakeAsync(RecordedReads.BytesPerSecond, cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => held);
        Task next = pace.TakeAsync(RecordedReads.MaxBatchBytes, CancellationToken.None);
        _time.Advance(TimeSpan.FromMilliseconds(126));
        await next.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_segment_retention_deletes_while_the_read_runs_ends_it_with_gone()
    {
        SegmentId later;
        using (Segment first = Begin(T0))
        {
            first.Gops(0, 2);
            first.Close();
        }

        using (Segment second = Begin(T0.AddSeconds(2)))
        {
            second.Gops(0, 2);
            second.Close();
            later = second.Id;
        }

        // Retention removes the second file while the first is being read.
        var reads = new RecordedReads(new DeletesOnOpen(new IndexedRecordings(_index, _store), _store, later), new Tier2CameraPolicy(() => _configuration), _time);
        Answer answer = await ReadAsync(Window(0, 4), reads);

        Assert.Equal(RecordedReads.Gone, answer.Reason);
        Assert.Equal(Times(0, 1.8), answer.Times);
    }

    [Fact]
    public async Task A_window_that_starts_before_the_oldest_footage_kept_says_so()
    {
        using (Segment segment = Begin(T0.AddSeconds(10)))
        {
            segment.Gops(0, 4);
            segment.Close();
        }

        Answer answer = await ReadAsync(Window(5, 12));

        Assert.Equal(RecordedReads.StartGone, answer.Reason);
        Assert.Equal(Times(10, 11.8), answer.Times);
    }

    [Fact]
    public async Task The_read_goes_on_into_the_next_segment_when_the_open_one_closes_during_the_wait()
    {
        Segment first = Begin(T0);
        first.Gops(0, 2);
        var batches = new List<Wire.RecordedBatch>();
        Wire.RecordedRead request = Window(1, 4);
        request.WaitMs = 5000;
        Task read = _reads.ReadAsync(request, batch => Add(batches, batch), CancellationToken.None);
        await _time.UntilAsync(time => time.ActiveTimers > 0);

        first.Close();
        first.Dispose();
        using Segment second = Begin(T0.AddSeconds(2));
        second.Gops(0, 2);
        _time.Advance(RecordedReads.PollEvery);
        await read.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(string.Empty, batches[^1].Reason);
        Assert.Equal(Times(1, 3.8), Units(batches).Select(unit => unit.PtsUnixMs));
    }

    [Fact]
    public async Task Times_never_go_back_where_segments_overlap()
    {
        using (Segment first = Begin(T0))
        {
            first.Gops(0, 4);
            first.Close();
        }

        // A clock step at a reconnect: the next segment starts a second and a half before the last one ended.
        using (Segment second = Begin(T0.AddMilliseconds(2500)))
        {
            second.Gops(0, 4);
            second.Close();
        }

        Answer answer = await ReadAsync(Window(0, 7));

        Assert.Equal(answer.Times.Order(), answer.Times);
        Assert.Equal(answer.Times.Distinct().Count(), answer.Times.Count);
        Assert.Equal(T0.AddMilliseconds(4500).ToUnixTimeMilliseconds(), answer.Times[20]);
    }

    [Fact]
    public async Task A_damaged_fragment_is_passed_over_and_counted()
    {
        using (Segment segment = Begin(T0))
        {
            segment.Gops(0, 2);
            segment.DamagedGop(2);
            segment.Gops(3, 2);
            segment.Close();
        }

        Answer answer = await ReadAsync(Window(0, 5));

        Assert.Equal((string.Empty, 1), (answer.Reason, answer.Batches[^1].FragmentsSkipped));
        Assert.Equal([.. Times(0, 1.8), .. Times(3, 4.8)], answer.Times);
    }

    /// <summary>Retention at work while a read runs: opening one segment removes another's file.</summary>
    private sealed class DeletesOnOpen(IRecordedFootage inner, ISegmentStore store, SegmentId victim) : IRecordedFootage
    {
        public IReadOnlyList<IndexedSegment> Segments(string cameraId, StreamRole stream, DateTimeOffset start, DateTimeOffset until) => inner.Segments(cameraId, stream, start, until);

        public IReadOnlyList<KeyframeEntry>? Keyframes(SegmentId id) => inner.Keyframes(id);

        public (DateTimeOffset Oldest, DateTimeOffset Newest)? Extent(string cameraId, StreamRole stream) => inner.Extent(cameraId, stream);

        public Stream? OpenRead(SegmentId id)
        {
            if (id != victim)
            {
                store.Delete(victim);
            }

            return inner.OpenRead(id);
        }
    }

    [Fact]
    public async Task A_camera_not_marked_for_tier_two_is_refused_before_anything_is_read()
    {
        using (Segment segment = Begin(T0, "drive"))
        {
            segment.Gops(0, 2);
            segment.Close();
        }

        Answer answer = await ReadAsync(Window(0, 2, "drive"));

        Assert.Equal((RecordedReads.NotAllowed, 0, 1), (answer.Reason, answer.Units.Count, answer.Batches.Count));
        Assert.Equal(0, _reads.Running);
    }

    [Fact]
    public async Task A_camera_the_next_configuration_removes_is_refused_from_then_on()
    {
        using (Segment segment = Begin(T0))
        {
            segment.Gops(0, 2);
            segment.Close();
        }

        Assert.Equal(string.Empty, (await ReadAsync(Window(0, 2))).Reason);

        // Pushed again without the camera (removed, or its plates and faces switched off): its footage stays and is not served.
        _configuration = CoreConfiguration.Empty with { Version = 2, Tier2Cameras = new HashSet<string>(["yard"], StringComparer.Ordinal) };
        Answer answer = await ReadAsync(Window(0, 2));

        Assert.Equal((RecordedReads.NotAllowed, 0), (answer.Reason, answer.Units.Count));
    }

    [Fact]
    public void The_pushed_configuration_marks_the_cameras_for_tier_two_reads()
    {
        var desired = new Wire.DesiredConfiguration { Version = 3 };
        desired.Cameras.Add(new Wire.CameraSettings { Id = "gate", Tier2Reads = true, Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.10/main", Recorded = true } } });
        desired.Cameras.Add(new Wire.CameraSettings { Id = "yard", Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.11/main", Recorded = true } } });

        CoreConfiguration core = WireMapping.ToCore(desired, 0, out _, out _);

        Assert.Equal(["gate"], core.Tier2Cameras);
    }

    private static IEnumerable<long> Times(double first, double last)
    {
        for (long ms = (long)(first * 1000); ms <= (long)(last * 1000); ms += 200)
        {
            yield return T0.AddMilliseconds(ms).ToUnixTimeMilliseconds();
        }
    }

    private static Wire.RecordedRead Window(double from, double to, string camera = "gate") => new()
    {
        CameraId = camera,
        Role = Wire.StreamRole.Main,
        FromUnixMs = T0.AddMilliseconds(from * 1000).ToUnixTimeMilliseconds(),
        ToUnixMs = T0.AddMilliseconds(to * 1000).ToUnixTimeMilliseconds(),
    };

    private static Task Add(List<Wire.RecordedBatch> batches, Wire.RecordedBatch batch)
    {
        lock (batches)
        {
            batches.Add(batch);
        }

        return Task.CompletedTask;
    }

    private static List<Wire.RecordedUnit> Units(List<Wire.RecordedBatch> batches)
    {
        lock (batches)
        {
            return [.. batches.SelectMany(batch => batch.Units)];
        }
    }

    private Task Waiting(string camera, CancellationToken cancellation)
    {
        Wire.RecordedRead request = Window(0, 30, camera);
        request.WaitMs = 10_000;
        return _reads.ReadAsync(request, _ => Task.CompletedTask, cancellation);
    }

    private async Task<Answer> ReadAsync(Wire.RecordedRead request, RecordedReads? reads = null)
    {
        var batches = new List<Wire.RecordedBatch>();
        await (reads ?? _reads).ReadAsync(request, batch => Add(batches, batch), CancellationToken.None);
        return new Answer(batches);
    }

    private Segment Begin(DateTimeOffset start, string camera = "gate", int sliceBytes = 40, bool otherSets = false) => new(this, new SegmentId(camera, StreamRole.Main, start), sliceBytes, otherSets);

    private sealed record Answer(List<Wire.RecordedBatch> Batches)
    {
        public List<Wire.RecordedUnit> Units => [.. Batches.SelectMany(batch => batch.Units)];

        public List<long> Times => [.. Units.Select(unit => unit.PtsUnixMs)];

        public string Reason => Batches[^1].Reason;
    }

    /// <summary>The footage with the keyframes left out, as for a row the index made from the file.</summary>
    private sealed class NoKeyframes(IRecordedFootage inner) : IRecordedFootage
    {
        public IReadOnlyList<IndexedSegment> Segments(string cameraId, StreamRole stream, DateTimeOffset start, DateTimeOffset until) => inner.Segments(cameraId, stream, start, until);

        public IReadOnlyList<KeyframeEntry>? Keyframes(SegmentId id) => null;

        public (DateTimeOffset Oldest, DateTimeOffset Newest)? Extent(string cameraId, StreamRole stream) => inner.Extent(cameraId, stream);

        public Stream? OpenRead(SegmentId id) => inner.OpenRead(id);
    }

    /// <summary>One segment being recorded: the store's writer, and the index told of each fragment as the recorder tells it.</summary>
    private sealed class Segment : IDisposable
    {
        private const long Frame = MediaTime.ClockRate / 5;

        private readonly RecordedReadsTests _test;
        private readonly FragmentedMp4Writer _mp4;
        private readonly ISegmentWriter _writer;
        private readonly int _sliceBytes;
        private long _size;
        private bool _closed;

        private readonly bool _otherSets;

        public Segment(RecordedReadsTests test, SegmentId id, int sliceBytes, bool otherSets)
        {
            _otherSets = otherSets;
            _test = test;
            _sliceBytes = sliceBytes;
            Id = id;
            _mp4 = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(VideoCodec.H264, Key(sliceBytes)));
            ReadOnlyMemory<byte> init = _mp4.CreateInitSegment();
            _writer = test._store.Begin(id, init);
            _size = init.Length;
            test._index.Opened(id, _size);
        }

        public SegmentId Id { get; }

        /// <summary>Appends GOPs of one second each, at seconds [first, first + count) from the segment's start.</summary>
        public void Gops(int first, int count)
        {
            for (int second = first; second < first + count; second++)
            {
                TimedGop(second);
            }
        }

        /// <summary>Appends the GOP of one second and says how long the store's append took.</summary>
        public TimeSpan TimedGop(int second)
        {
            byte[] fragment = Fragment(second);
            long offset = _size;
            long started = Stopwatch.GetTimestamp();
            _writer.Append(fragment);
            TimeSpan took = Stopwatch.GetElapsedTime(started);
            _size += fragment.Length;
            long start = second * MediaTime.ClockRate;
            _test._index.Grown(Id, _size, start + MediaTime.ClockRate, new KeyframeEntry((uint)start, (uint)offset));
            return took;
        }

        /// <summary>Appends the first half of the GOP of a second, as a reader meets a fragment the writer is in the middle of.</summary>
        public void HalfOfNextGop(int second)
        {
            byte[] fragment = Fragment(second);
            _writer.Append(fragment.AsMemory(0, fragment.Length / 2));
        }

        public void Close()
        {
            _writer.Complete();
            _test._index.Closed(Id);
            _closed = true;
        }

        public void Dispose()
        {
            _writer.Dispose();
            if (!_closed)
            {
                _test._index.Closed(Id);
            }
        }

        /// <summary>Appends the GOP of one second with its first NAL length running past its sample: a damaged fragment whose boxes are whole.</summary>
        public void DamagedGop(int second)
        {
            byte[] fragment = Fragment(second);
            int moof = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(fragment);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(fragment.AsSpan(moof + 8), 0x7FFFFFFF);
            long offset = _size;
            _writer.Append(fragment);
            _size += fragment.Length;
            long start = second * MediaTime.ClockRate;
            _test._index.Grown(Id, _size, start + MediaTime.ClockRate, new KeyframeEntry((uint)start, (uint)offset));
        }

        private byte[] Key(int sliceBytes) => _otherSets
            ? TestStreams.AnnexB(TestStreams.OtherSps264, TestStreams.OtherPps264, TestStreams.Slice264(idr: true, sliceBytes))
            : TestStreams.Keyframe264(sliceBytes);

        private byte[] Fragment(int second)
        {
            long start = second * MediaTime.ClockRate;
            AccessUnit[] units =
            [
                new(new MediaTime(start), true, Key(_sliceBytes)),
                .. Enumerable.Range(1, 4).Select(i => new AccessUnit(new MediaTime(start + (i * Frame)), false, TestStreams.Delta264(_sliceBytes))),
            ];
            return _mp4.WriteFragment(units, new MediaTime(start + MediaTime.ClockRate), allowDeltaStart: false).ToArray();
        }
    }
}
