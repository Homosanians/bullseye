using System.Collections.Concurrent;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Cameras;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Time;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Adoption;

/// <summary>One profile as the wizard shows it, and the stream address behind it, which never leaves the server.</summary>
/// <remarks>Not a record: a record prints every member, and the address may hold what works like a password.</remarks>
public sealed class AdoptionProfile(string token, string name, string? codec, int? width, int? height, int? frameRate, Uri address)
{
    private Uri? _address = address ?? throw new ArgumentNullException(nameof(address));

    public string Token { get; } = token;

    public string Name { get; } = name;

    /// <summary>As the camera names it (<c>H264</c>), for display; null for a camera added by its addresses.</summary>
    public string? Codec { get; } = codec;

    public int? Width { get; } = width;

    public int? Height { get; } = height;

    public int? FrameRate { get; } = frameRate;

    /// <summary>The stream address; gone once the adoption is forgotten. Read under the adoption's gate.</summary>
    /// <exception cref="InvalidOperationException">The adoption was forgotten.</exception>
    public Uri Address => _address ?? throw new InvalidOperationException("The adoption was forgotten with its stream addresses.");

    internal void ForgetAddress() => _address = null;

    public override string ToString() => $"{nameof(AdoptionProfile)} {Token}";
}

/// <summary>Which profile is recorded as main and which as sub. Equal tokens: the camera has one stream, main and sub at once.</summary>
public readonly record struct StreamRoles(string Main, string Sub)
{
    public bool OneStream => Main == Sub;
}

/// <summary>
/// An adoption in progress. It holds the camera's credential in memory, never on disk, for at
/// most <see cref="AdoptionService.Lifetime"/>, and lets go of it the moment it is forgotten.
/// Not a record: a record prints every member.
/// </summary>
public sealed class PendingAdoption
{
    private string? _userName;
    private string? _password;
    private StreamCredential? _streamLogin;

    internal PendingAdoption(string id, FoundCamera? found, string name, string manufacturer, string model, string host, string userName, string password, IReadOnlyList<AdoptionProfile> profiles, StreamRoles roles, DateTimeOffset created)
    {
        Id = id;
        Found = found;
        Name = name;
        Manufacturer = manufacturer;
        Model = model;
        Host = host;
        _userName = userName;
        _password = password;
        Profiles = profiles;
        Roles = roles;
        Created = created;
    }

    public string Id { get; }

    /// <summary>Null for a camera added by its stream addresses.</summary>
    public FoundCamera? Found { get; }

    /// <summary>The name the camera is shown under, and its id is made from.</summary>
    public string Name { get; }

    public string Manufacturer { get; }

    public string Model { get; }

    /// <summary>The host the camera is reached on, without a port.</summary>
    public string Host { get; }

    public IReadOnlyList<AdoptionProfile> Profiles { get; }

    public DateTimeOffset Created { get; }

    /// <summary>The preview the test starts in the media core, spelled like a camera id.</summary>
    public string PreviewId => "p" + Id;

    /// <summary>The roles as they are now. Changed under <see cref="Gate"/> only.</summary>
    public StreamRoles Roles { get; internal set; }

    /// <summary>The roles whose last test passed; null when the current roles were not tested or failed.</summary>
    internal StreamRoles? Passed { get; set; }

    /// <summary>Cancelled when the adoption is forgotten: confirmed, cancelled or expired.</summary>
    internal CancellationTokenSource Ending { get; } = new();

    internal Lock Gate { get; } = new();

    internal TestRun? Run { get; set; }

    internal ITimer? Expiry { get; set; }

    internal bool Ended { get; set; }

    internal string UserName => _userName ?? throw new InvalidOperationException("The adoption was forgotten with its login.");

    internal string Password => _password ?? throw new InvalidOperationException("The adoption was forgotten with its login.");

    /// <summary>The streams' own login, when the ONVIF stream addresses carried one that differs from the ONVIF login.</summary>
    internal StreamCredential? StreamLogin
    {
        get => _password is null ? throw new InvalidOperationException("The adoption was forgotten with its login.") : _streamLogin;
        set => _streamLogin = value;
    }

    /// <summary>The HTTPS certificate the user trusted for the camera's ONVIF service before its login was sent; kept with the camera when it is adopted.</summary>
    public CameraCertificate? Certificate { get; internal set; }

    /// <summary>The user name the streams are dialled with.</summary>
    internal string StreamUserName => StreamLogin?.UserName ?? UserName;

    /// <summary>The password the streams are dialled with.</summary>
    internal string StreamPassword => StreamLogin?.Password ?? Password;

    /// <summary>Lets go of the login and of the stream addresses, which are the camera's secret too.</summary>
    internal void ForgetLogin()
    {
        _userName = null;
        _password = null;
        _streamLogin = null;
        foreach (AdoptionProfile profile in Profiles)
        {
            profile.ForgetAddress();
        }
    }

    public override string ToString() => $"{nameof(PendingAdoption)} {Id}";
}

/// <summary>What one assigned stream showed in the test, in the API's terms.</summary>
public sealed record StreamTestEntry(string Role, bool Connected, string? Codec, int? Width, int? Height, double? FrameRate, double? GopSeconds, double? BitsPerSecond, string? Problem);

/// <summary>One finished test: one entry per assigned stream, main first.</summary>
public sealed record StreamTestOutcome(IReadOnlyList<StreamTestEntry> Streams, bool Passed, long? StorageBytesPerDay);

/// <summary>The adoption asked for does not exist, or ended while the request waited.</summary>
public sealed class AdoptionGoneException : Exception
{
    public AdoptionGoneException()
        : base("The adoption was not found.")
    {
    }

    public AdoptionGoneException(string message)
        : base(message)
    {
    }

    public AdoptionGoneException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Why a confirmation did not make a camera.</summary>
public enum ConfirmRefusal
{
    None,

    /// <summary>The current roles were not tested, or their test failed.</summary>
    NotTested,

    /// <summary>A camera with this device service, or this main stream address, is a device already.</summary>
    CameraExists,

    /// <summary>The store refused the id as a live camera's: a race with another add.</summary>
    IdTaken,

    /// <summary>The store refused the id as a deleted camera's whose footage is kept.</summary>
    IdRetired,
}

/// <summary>What a confirmation made, or why it made nothing. On a refusal the adoption is kept.</summary>
public sealed record ConfirmOutcome(CameraRecord? Camera, ConfirmRefusal Refusal);

/// <summary>A preview of an adoption for the preview socket: the media core's preview id, and a token cancelled when the adoption ends.</summary>
public readonly record struct AdoptionPreview(string PreviewId, CancellationToken Ended);

/// <summary>
/// The adoptions in progress, in memory only. A browser tab that is closed deletes nothing, so
/// every adoption has a timer of its own: <see cref="Lifetime"/> after it was made it is forgotten
/// with its credential, its test is cancelled, and its preview is stopped.
/// <para>
/// The stream test: one run per adoption at a time, never two against one camera. A second
/// request while a run is going joins it; a change of roles cancels it and its waiters join a run
/// of the new roles; it is cancelled when its last waiter goes away, and when the adoption is
/// forgotten (its waiters get <see cref="AdoptionGoneException"/>). A run lasts at most
/// <see cref="TestLimit"/> on the injected clock and then fails with
/// <see cref="MediaUnavailableException"/>.
/// </para>
/// </summary>
public sealed class AdoptionService(IMediaCore media, CameraStore cameras, MediaLink link, TimeProvider time, ILogger logger, CameraClockWatch? clocks = null) : IDisposable
{
    /// <summary>The longest the first set of a new camera's clock holds up the adoption. A camera that is slower is adopted all the same.</summary>
    public static readonly TimeSpan ClockSyncLimit = TimeSpan.FromSeconds(10);

    /// <summary>How long an adoption nobody confirms or cancels is kept.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    /// <summary>The longest one stream test takes, the media core's answer included.</summary>
    public static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(20);

    /// <summary>How long the media core waits for the measurements: well inside <see cref="TestLimit"/>, so it answers with what it measured.</summary>
    public const int TestWaitSeconds = 12;

    /// <summary>How long a stream may be silent in the test before the media core connects again.</summary>
    public const int TestSilenceSeconds = 10;

    /// <summary>The most adoptions open at once; a new one beyond it pushes out the oldest. Each holds a login and, once tested, a camera connection.</summary>
    public const int MaxOpen = 32;

    /// <summary>The longest text of the media core's own kept for a stream's problem.</summary>
    private const int MaxProblemLength = 300;

    private readonly ConcurrentDictionary<string, PendingAdoption> _open = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _confirming = new(1, 1);

    public int Open => _open.Count;

    /// <summary>Starts an adoption with the default roles. When <see cref="MaxOpen"/> are open, the oldest is forgotten first: abandoned tabs leave them behind.</summary>
    public PendingAdoption Begin(FoundCamera? found, string name, string manufacturer, string model, string host, string userName, string password, IReadOnlyList<AdoptionProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        while (_open.Count >= MaxOpen && _open.Values.MinBy(open => open.Created) is { } oldest)
        {
            Forget(oldest.Id, "too many adoptions were open");
        }

        // A profile whose codec the camera did not report is the last choice for main and for sub: a known one is preferred.
        IEnumerable<AdoptionProfile> known = profiles.Where(profile => !string.IsNullOrWhiteSpace(profile.Codec));
        (string main, string sub) = StreamRoleDefaults.Choose([.. (known.Any() ? known : profiles).Select(profile => (profile.Token, profile.Width, profile.Height))]);
        string id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var adoption = new PendingAdoption(id, found, name, manufacturer, model, host, userName, password, profiles, new StreamRoles(main, sub), time.GetUtcNow());
        _open[id] = adoption;
        lock (adoption.Gate)
        {
            adoption.Expiry = time.CreateTimer(_ => Forget(id, "it was not finished in time"), null, Lifetime, Timeout.InfiniteTimeSpan);
        }

        ControlLog.AdoptionBegun(logger, id, found is null ? "stream addresses" : "ONVIF");
        return adoption;
    }

    public PendingAdoption? Find(string? id) => id is not null && _open.TryGetValue(id, out PendingAdoption? adoption) ? adoption : null;

    /// <summary>The preview id of an open adoption, for the preview socket (Task 28).</summary>
    public string? PreviewOf(string adoptionId) => Find(adoptionId)?.PreviewId;

    /// <summary>
    /// The preview of an open adoption for a preview socket: relay while <see cref="AdoptionPreview.Ended"/>
    /// is not cancelled, and close when it is (the adoption was confirmed, cancelled or expired). Null for no such adoption.
    /// </summary>
    public AdoptionPreview? Preview(string adoptionId)
    {
        if (Find(adoptionId) is not { } adoption)
        {
            return null;
        }

        lock (adoption.Gate)
        {
            return adoption.Ended ? null : new AdoptionPreview(adoption.PreviewId, adoption.Ending.Token);
        }
    }

    /// <returns>False when a token names no profile of this adoption.</returns>
    /// <exception cref="AdoptionGoneException">The adoption ended.</exception>
    public bool AssignRoles(PendingAdoption adoption, string? main, string? sub)
    {
        ArgumentNullException.ThrowIfNull(adoption);
        if (!adoption.Profiles.Any(profile => profile.Token == main) || !adoption.Profiles.Any(profile => profile.Token == sub))
        {
            return false;
        }

        var roles = new StreamRoles(main!, sub!);
        TestRun? superseded = null;
        lock (adoption.Gate)
        {
            if (adoption.Ended)
            {
                throw new AdoptionGoneException();
            }

            if (adoption.Roles != roles)
            {
                // What was tested is no longer what would be recorded; a test of the old roles is of no use.
                adoption.Roles = roles;
                adoption.Passed = null;
                superseded = Detach(adoption, TestEnd.Superseded);
            }
        }

        superseded?.Cancel();
        return true;
    }

    /// <summary>Runs the stream test of the current roles, or joins the run that is going.</summary>
    /// <exception cref="AdoptionGoneException">There is no such adoption, or it ended during the test.</exception>
    /// <exception cref="MediaUnavailableException">The media core did not answer, or not within <see cref="TestLimit"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> was cancelled: the client went away.</exception>
    public async Task<StreamTestOutcome> TestAsync(string id, CancellationToken cancellation)
    {
        while (true)
        {
            PendingAdoption adoption = Find(id) ?? throw new AdoptionGoneException();
            TestRun run;
            lock (adoption.Gate)
            {
                if (adoption.Ended)
                {
                    throw new AdoptionGoneException();
                }

                if (adoption.Run is null)
                {
                    adoption.Run = new TestRun(adoption.Roles);
                    adoption.Run.Task = RunAsync(adoption, adoption.Run);
                }

                run = adoption.Run;
                run.Waiters++;
            }

            try
            {
                return await run.Task.WaitAsync(cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && run.End == TestEnd.Superseded)
            {
                // The roles changed during the run: test the new ones.
                continue;
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new AdoptionGoneException();
            }
            finally
            {
                bool abandoned = false;
                lock (adoption.Gate)
                {
                    run.Waiters--;
                    if (run.Waiters == 0 && !run.Task.IsCompleted)
                    {
                        // Nobody waits for the answer any more: the camera connection is not kept busy for nothing.
                        abandoned = run.Ends(TestEnd.Abandoned);
                        if (adoption.Run == run)
                        {
                            adoption.Run = null;
                        }
                    }
                }

                if (abandoned)
                {
                    run.Cancel();
                }
            }
        }
    }

    /// <summary>Makes the adoption a camera, if its current roles passed their test. The adoption is forgotten only when it did.</summary>
    /// <exception cref="AdoptionGoneException">There is no such adoption.</exception>
    /// <exception cref="ArgumentException">The store refused the camera as described (a bug or a camera's odd text).</exception>
    public async Task<ConfirmOutcome> ConfirmAsync(string id, CancellationToken cancellation, string? name = null, string? addedByUserId = null)
    {
        // One at a time: two clicks on "Start recording" must not add the same camera twice, as gate and gate-2.
        await _confirming.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            PendingAdoption adoption = Find(id) ?? throw new AdoptionGoneException();
            StreamRoles roles;
            string userName;
            string password;
            StreamCredential? streamLogin;
            Uri main;
            Uri? sub;
            lock (adoption.Gate)
            {
                if (adoption.Ended)
                {
                    throw new AdoptionGoneException();
                }

                if (adoption.Passed != adoption.Roles)
                {
                    return new ConfirmOutcome(null, ConfirmRefusal.NotTested);
                }

                roles = adoption.Roles;
                userName = adoption.UserName;
                password = adoption.Password;
                streamLogin = adoption.StreamLogin;
                main = adoption.Profiles.First(profile => profile.Token == roles.Main).Address;
                sub = roles.OneStream ? null : adoption.Profiles.First(profile => profile.Token == roles.Sub).Address;
            }

            if (IsDeviceAlready(adoption.Found?.DeviceService, main))
            {
                return new ConfirmOutcome(null, ConfirmRefusal.CameraExists);
            }

            // The name the user gave when confirming (adopting several cameras sends each its own), else the camera's.
            string storedName = name ?? adoption.Name;
            var record = new CameraRecord(
                CameraNaming.Unique(storedName, cameras.TakenIds()),
                storedName,
                adoption.Manufacturer,
                adoption.Model,
                adoption.Host,
                adoption.Found?.DeviceService,
                adoption.Found is null ? null : roles.Main,
                adoption.Found is null || roles.OneStream ? null : roles.Sub,
                time.GetUtcNow())
            {
                Certificate = adoption.Certificate,
            };

            // The camera's clock is set from the box once, with the login that has just worked, before the camera is stored. It cannot stop the
            // adoption: a camera that refuses, or does not answer, is adopted and raises its alert.
            if (clocks is not null && adoption.Found?.DeviceService is { } onvif)
            {
                await clocks.SyncNewAsync(record.Id, onvif, userName, password, ClockSyncLimit, cancellation).ConfigureAwait(false);
            }

            try
            {
                cameras.Add(record, new CameraSecret(userName, password, main, sub) { StreamLogin = streamLogin }, addedByUserId);
            }
            catch (CameraExistsException)
            {
                return new ConfirmOutcome(null, ConfirmRefusal.IdTaken);
            }
            catch (CameraIdRetiredException)
            {
                return new ConfirmOutcome(null, ConfirmRefusal.IdRetired);
            }

            link.Changed();
            ControlLog.CameraAdopted(logger, record.Id, id);
            Forget(id, "it was confirmed");
            return new ConfirmOutcome(record, ConfirmRefusal.None);
        }
        finally
        {
            _confirming.Release();
        }
    }

    /// <summary>
    /// True when a camera with this device service (host and port), or for a camera added by its
    /// addresses this main stream address, is a device already.
    /// </summary>
    public bool IsDeviceAlready(Uri? deviceService, Uri? mainAddress)
    {
        if (deviceService is not null)
        {
            return IsDeviceAlready(cameras.List(), deviceService);
        }

        return mainAddress is not null && cameras.ListWithSecrets().Any(camera => camera.Secret?.MainAddress == mainAddress);
    }

    /// <summary>True when one of <paramref name="devices"/> has this device service (host and port): for a caller that asks about many with one read of the store.</summary>
    public static bool IsDeviceAlready(IReadOnlyList<CameraRecord> devices, Uri deviceService)
    {
        ArgumentNullException.ThrowIfNull(devices);
        return devices.Any(camera => DeviceServices.SameCamera(camera.DeviceService, deviceService));
    }

    /// <summary>
    /// Forgets the adoption with its login: cancels its test, ends its preview sockets
    /// (<see cref="AdoptionPreview.Ended"/>) and stops its preview in the media core without
    /// waiting for the answer.
    /// </summary>
    /// <returns>False when there was no such adoption.</returns>
    public bool Forget(string? id, string why)
    {
        if (id is null || !_open.TryRemove(id, out PendingAdoption? adoption))
        {
            return false;
        }

        TestRun? running;
        lock (adoption.Gate)
        {
            adoption.Ended = true;
            adoption.Expiry?.Dispose();
            running = Detach(adoption, TestEnd.Ended);
            adoption.Passed = null;
            adoption.ForgetLogin();
        }

        running?.Cancel();
        adoption.Ending.Cancel();
        ControlLog.AdoptionForgotten(logger, id, why);
        _ = StopPreviewAsync(adoption.PreviewId);
        return true;
    }

    /// <summary>
    /// At shutdown: every adoption ends and lets go of its login. The previews are not stopped, the
    /// media core may be gone already; they end by themselves with their lifetime.
    /// </summary>
    public void Dispose()
    {
        foreach (string id in _open.Keys.ToList())
        {
            if (_open.TryRemove(id, out PendingAdoption? adoption))
            {
                TestRun? running;
                lock (adoption.Gate)
                {
                    adoption.Ended = true;
                    adoption.Expiry?.Dispose();
                    running = Detach(adoption, TestEnd.Ended);
                    adoption.ForgetLogin();
                }

                running?.Cancel();
                adoption.Ending.Cancel();
            }
        }

        // _confirming is left to the collector: a confirmation that holds it at shutdown releases it after this.
    }

    /// <summary>
    /// Under the adoption's gate: takes the running test off the adoption and records why it ends.
    /// The caller cancels it after letting go of the gate, because cancelling runs the waiters'
    /// continuations on the spot, and one of them may start the next run.
    /// </summary>
    private static TestRun? Detach(PendingAdoption adoption, TestEnd why)
    {
        TestRun? run = adoption.Run;
        adoption.Run = null;
        return run is not null && run.Ends(why) ? run : null;
    }

    private async Task StopPreviewAsync(string previewId)
    {
        try
        {
            await media.StopPreviewAsync(previewId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            // The preview ends by itself at the end of its lifetime, which is the adoption's.
            ControlLog.PreviewNotStopped(logger, previewId);
        }
    }

    private async Task<StreamTestOutcome> RunAsync(PendingAdoption adoption, TestRun run)
    {
        // Off the caller's thread: the run belongs to the adoption, not to the request that started it.
        await Task.Yield();
        try
        {
            return await RunOnceAsync(adoption, run).ConfigureAwait(false);
        }
        finally
        {
            bool ended;
            lock (adoption.Gate)
            {
                if (adoption.Run == run)
                {
                    adoption.Run = null;
                }

                run.Dispose();
                ended = adoption.Ended;
            }

            // The adoption may have been forgotten while the preview was being started, after its
            // stop went out: stop it again, so no preview keeps the login and the camera busy.
            if (ended)
            {
                _ = StopPreviewAsync(adoption.PreviewId);
            }
        }
    }

    private async Task<StreamTestOutcome> RunOnceAsync(PendingAdoption adoption, TestRun run)
    {
        Wire.PreviewRequest request;
        string[] hosts;
        string[] login;
        lock (adoption.Gate)
        {
            // Ending is decided under the gate and the token is cancelled after it, so both are asked.
            ThrowWhenOver(adoption, run);
            hosts = [adoption.Host, .. adoption.Profiles.Select(profile => profile.Address.Host)];

            // A user name of one or two letters would match too much ordinary text to tell anything.
            login = [.. new[] { adoption.Password, adoption.UserName.Length >= 3 ? adoption.UserName : string.Empty, adoption.StreamPassword, adoption.StreamUserName.Length >= 3 ? adoption.StreamUserName : string.Empty }.Where(part => part.Length > 0).Distinct()];
            TimeSpan left = adoption.Created + Lifetime - time.GetUtcNow();
            request = new Wire.PreviewRequest
            {
                PreviewId = adoption.PreviewId,
                UserName = adoption.StreamUserName,
                Password = adoption.StreamPassword,
                WaitSeconds = TestWaitSeconds,

                // The preview lives as long as the adoption: the page opens its sockets after the test.
                LifetimeSeconds = (int)Math.Clamp(Math.Ceiling(left.TotalSeconds), 10, Lifetime.TotalSeconds),
            };
            request.Streams.Add(new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = Address(adoption, run.Roles.Main), SilenceSeconds = TestSilenceSeconds });
            if (!run.Roles.OneStream)
            {
                request.Streams.Add(new Wire.StreamSettings { Role = Wire.StreamRole.Sub, Address = Address(adoption, run.Roles.Sub), SilenceSeconds = TestSilenceSeconds });
            }
        }

        using var limit = new CancellationTokenSource(TestLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(run.Token, limit.Token);
        Wire.PreviewReply? reply = null;
        string? refused = null;
        try
        {
            reply = await media.StartPreviewAsync(request, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !run.Token.IsCancellationRequested)
        {
            throw new MediaUnavailableException("The media core did not finish the stream test in time.");
        }
        catch (MediaRefusedException error) when (!error.LimitReached)
        {
            // Never the core's own reason: whatever it says, the answer stays independent of it.
            refused = RefusedText;
        }
        finally
        {
            request.Password = string.Empty;
            request.UserName = string.Empty;
        }

        StreamTestOutcome outcome = Outcome(run.Roles, reply, refused, hosts, login);
        lock (adoption.Gate)
        {
            // An answer for roles that changed, or for an adoption that ended, is nobody's answer.
            ThrowWhenOver(adoption, run);
            if (adoption.Run == run)
            {
                adoption.Run = null;
                if (!adoption.Ended && adoption.Roles == run.Roles)
                {
                    adoption.Passed = outcome.Passed ? run.Roles : null;
                }
            }
        }

        int connected = outcome.Streams.Count(stream => stream.Connected);
        ControlLog.AdoptionTested(logger, adoption.Id, outcome.Passed, connected, outcome.Streams.Count);
        return outcome;
    }

    /// <summary>Under the adoption's gate: the run is cancelled if the adoption ended or the run was told to end.</summary>
    private static void ThrowWhenOver(PendingAdoption adoption, TestRun run)
    {
        if (adoption.Ended || run.End != TestEnd.None)
        {
            throw new OperationCanceledException("The stream test was given up.");
        }

        run.Token.ThrowIfCancellationRequested();
    }

    /// <summary>One entry per stream asked for, main first, whatever the reply holds or lacks.</summary>
    private static StreamTestOutcome Outcome(StreamRoles roles, Wire.PreviewReply? reply, string? refused, IReadOnlyList<string> hosts, IReadOnlyList<string> login)
    {
        var streams = new List<StreamTestEntry>();
        double bitsPerSecond = 0;
        bool measured = true;
        foreach (Wire.StreamRole role in roles.OneStream ? [Wire.StreamRole.Main] : (Wire.StreamRole[])[Wire.StreamRole.Main, Wire.StreamRole.Sub])
        {
            string name = role == Wire.StreamRole.Main ? "main" : "sub";
            Wire.PreviewStream? found = reply?.Streams.FirstOrDefault(stream => stream.Role == role);
            if (found is null || !found.Connected || found.Codec.Length == 0)
            {
                string problem = refused
                    ?? (found is not null && Plain(found.Problem, hosts, login) is { } said ? said
                    : found is null ? "The recorder did not report on this stream."
                    : "No picture arrived from this stream in time.");
                streams.Add(new StreamTestEntry(name, false, null, null, null, null, null, null, problem));
                measured = false;
                continue;
            }

            if (found.HasBitsPerSecond && found.BitsPerSecond >= 0)
            {
                bitsPerSecond += found.BitsPerSecond;
            }
            else
            {
                measured = false;
            }

            streams.Add(new StreamTestEntry(
                name,
                true,
                found.Codec,
                found.Width > 0 ? found.Width : null,
                found.Height > 0 ? found.Height : null,
                found.HasFramesPerSecond ? Math.Round(found.FramesPerSecond, 2) : null,
                found.HasGopSeconds ? Math.Round(found.GopSeconds, 2) : null,
                found.HasBitsPerSecond && found.BitsPerSecond >= 0 ? found.BitsPerSecond : null,
                null));
        }

        bool passed = streams.All(stream => stream.Connected);

        // Decimal bytes for a day of both streams at their measured rates; unknown unless every stream was measured.
        long? perDay = measured ? (long)Math.Round(bitsPerSecond / 8 * 86_400) : null;
        return new StreamTestOutcome(streams, passed, perDay);
    }

    /// <summary>The media core's words, one line and bounded; null when there are none.</summary>
    /// <summary>
    /// The media core's words for a stream, as one line without control or format characters and at
    /// most <see cref="MaxProblemLength"/> long; null when there are none. Text that looks as if it
    /// could hold an address or a login (<c>://</c>, <c>@</c>, a password parameter, a host of this
    /// adoption) becomes <see cref="ProblemText"/>: the contract says the core never sends such
    /// text, and this keeps it so whatever the core does.
    /// </summary>
    private static string? Plain(string? text, IReadOnlyList<string> hosts, IReadOnlyList<string> login)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string line = new([.. text.Where(letter => !char.IsControl(letter) && char.GetUnicodeCategory(letter) != System.Globalization.UnicodeCategory.Format)]);
        line = line.Trim();
        if (line.Length == 0)
        {
            return null;
        }

        if (line.Contains("://", StringComparison.Ordinal)
            || line.Contains('@', StringComparison.Ordinal)
            || Bullseye.Diagnostics.SecretRedactor.HoldsPasswordParameter(line)
            || hosts.Any(host => host.Length > 0 && line.Contains(host.Trim('[', ']'), StringComparison.OrdinalIgnoreCase))
            || login.Any(part => line.Contains(part, StringComparison.Ordinal))
            || HoldsAddressLiteral(line))
        {
            return ProblemText;
        }

        return line.Length > MaxProblemLength ? line[..MaxProblemLength] : line;
    }

    /// <summary>True when a word of the text, without the punctuation around it, is a dotted IPv4 or an IPv6 address.</summary>
    private static bool HoldsAddressLiteral(string line) =>
        line.Split((char[])[' ', '\t', ',', ';', '(', ')', '<', '>', '"', '\''], StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Trim('.', ':', '[', ']'))
            .Any(word => (word.Count(letter => letter == '.') == 3 || word.Count(letter => letter == ':') >= 2)
                && System.Net.IPAddress.TryParse(word, out _));

    /// <summary>What a stream's problem says when the media core's words cannot be shown.</summary>
    public const string ProblemText = "The stream could not be opened. Check the address and the login.";

    /// <summary>What every stream says when the media core refused the preview as a whole.</summary>
    public const string RefusedText = "The recorder refused these stream addresses.";

    private static string Address(PendingAdoption adoption, string token) => adoption.Profiles.First(profile => profile.Token == token).Address.OriginalString;
}

internal enum TestEnd
{
    None,
    Superseded,
    Abandoned,
    Ended,
}

/// <summary>One run of the stream test. Its members other than <see cref="Task"/> are read and changed under the adoption's gate, disposal included.</summary>
internal sealed class TestRun(StreamRoles roles) : IDisposable
{
    private readonly CancellationTokenSource _cancel = new();
    private bool _disposed;

    public StreamRoles Roles { get; } = roles;

    public Task<StreamTestOutcome> Task { get; set; } = null!;

    public int Waiters { get; set; }

    public TestEnd End { get; private set; }

    public CancellationToken Token => _cancel.Token;

    /// <summary>Under the adoption's gate: records why the run ends. False when it was ending already or is over.</summary>
    public bool Ends(TestEnd why)
    {
        if (End != TestEnd.None || _disposed)
        {
            return false;
        }

        End = why;
        return true;
    }

    /// <summary>Outside the adoption's gate, after <see cref="Ends"/>: stops the run. A run that is over meanwhile is left as it is.</summary>
    public void Cancel()
    {
        try
        {
            _cancel.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It finished between the decision and now.
        }
    }

    /// <summary>Under the adoption's gate, when the run is over.</summary>
    public void Dispose()
    {
        _disposed = true;
        _cancel.Dispose();
    }
}
