using System.Net;
using System.Net.Sockets;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Hosting;

/// <summary>What the throttle says to an attempt to sign in.</summary>
/// <param name="Allowed">True when the password may be checked now.</param>
/// <param name="RetryAfterSeconds">When refused, the wait in whole seconds, rounded up and at least 1: the value of <c>Retry-After</c>. Zero when allowed.</param>
public readonly record struct SignInAdmission(bool Allowed, int RetryAfterSeconds);

/// <summary>
/// Slows down password guessing without letting a guesser keep the owner out.
/// <para>
/// Three counts of failed sign-ins are kept, each forgotten <see cref="Memory"/> after its last failure:
/// </para>
/// <list type="bullet">
/// <item>
/// per source and name. The first four failures cost nothing. From the fifth
/// (<see cref="PairFailuresBeforeDelay"/>) each failure makes that source wait before its next
/// attempt at that name: <see cref="FirstDelay"/>, then twice as long after every further failure,
/// up to <see cref="MaxDelay"/> (30 s, 1, 2, 4, 8, 15, 15, … minutes).
/// </item>
/// <item>
/// per source, over all names, so that trying many names does not get around the first count. From
/// the twentieth failure (<see cref="AddressFailuresBeforeDelay"/>) the source waits before its
/// next attempt at any name, on the same doubling schedule.
/// </item>
/// <item>
/// per name, over all sources. This one never refuses anybody. Past <see cref="NameFailureCeiling"/>
/// failures a source loses its four free failures for that name: it waits from its first failure,
/// on the same schedule. A guesser with many addresses then has one guess per address and wait,
/// not five.
/// </item>
/// </list>
/// <para>
/// So an attempt is refused only for what its own source did. A right password from a source that
/// has not been failing is never refused because other sources failed, whatever they did to the
/// name: nobody on the network can lock the owner out. What a guesser who shares the owner's source
/// does (the same address, see below) does reach the owner; nothing in a request tells the two apart.
/// </para>
/// <para>
/// The source is the client's address as the caller gives it: the socket's, or in proxy mode the
/// one in the trusted forwarded header (the caller decides, not this class). An IPv4 address is a
/// source of its own, also when written as IPv6 (<c>::ffff:a.b.c.d</c>). IPv6 addresses are taken by
/// their first 64 bits, because one machine has a whole network of them to choose from. No address
/// is one shared source.
/// </para>
/// <para>
/// An attempt is counted as a failure when it is let in (<see cref="Begin"/>) and taken back when
/// it turns out right (<see cref="Succeeded"/>), so any number of attempts at the same moment get
/// through only as far as one after another would. A refused attempt is not counted and does not
/// lengthen the wait. The caller must not check the password of a refused attempt: that is what
/// keeps the processor time a guesser can take bounded per source.
/// </para>
/// <para>
/// Kept in memory, at most <see cref="MaxEntries"/> counts, each of a bounded size (a name too long
/// to be an account's shares one count with every other such name). When a new count finds no room,
/// the forgotten ones go first, and then a tenth of the rest: those not waiting before those
/// waiting, fewer failures before more, older before newer. A flood of names or addresses thus
/// pushes out its own single failures, not a wait in force. A restart forgets everything: the worst
/// that follows is that a guesser gets its free failures again.
/// </para>
/// <para>
/// Time is the clock's steady time, so a change of the wall clock neither ends nor lengthens a wait.
/// Threads: any.
/// </para>
/// </summary>
public sealed class SignInThrottle(TimeProvider time)
{
    /// <summary>The failure for one name from one source that starts the waits.</summary>
    public const int PairFailuresBeforeDelay = 5;

    /// <summary>The failure from one source, over all names, that starts the waits for that source.</summary>
    public const int AddressFailuresBeforeDelay = 20;

    /// <summary>Past this many failures for one name, over all sources, a source waits from its first failure for that name.</summary>
    public const int NameFailureCeiling = 100;

    /// <summary>The counts kept at most.</summary>
    public const int MaxEntries = 10_000;

    /// <summary>The first wait.</summary>
    public static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(30);

    /// <summary>The longest wait.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(15);

    /// <summary>A count is forgotten this long after its last failure. Longer than <see cref="MaxDelay"/>, so a wait never outlives its count.</summary>
    public static readonly TimeSpan Memory = TimeSpan.FromMinutes(30);

    private const string NoAddress = "none";
    private const string TooLongName = "\u0000too-long";

    private readonly Lock _gate = new();
    private readonly Dictionary<Key, Entry> _entries = [];

    private enum Kind : byte
    {
        Pair,
        Address,
        Name,
    }

    /// <summary>How many counts are remembered right now.</summary>
    public int TrackedEntries
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Asks whether an attempt may check its password now, and counts it if so. Call
    /// <see cref="Succeeded"/> when the password was right; when it was wrong, nothing more.
    /// </summary>
    /// <param name="address">The client's address, or null when there is none.</param>
    /// <param name="name">The user name as it was typed.</param>
    public SignInAdmission Begin(IPAddress? address, string? name)
    {
        string source = BucketOf(address);
        string who = NameKeyOf(name);
        var pairKey = new Key(Kind.Pair, source, who);
        var addressKey = new Key(Kind.Address, source, string.Empty);
        var nameKey = new Key(Kind.Name, string.Empty, who);
        long now = time.GetTimestamp();
        lock (_gate)
        {
            long until = Math.Max(Live(pairKey, now)?.BlockedUntil ?? 0, Live(addressKey, now)?.BlockedUntil ?? 0);
            if (until > now)
            {
                double seconds = time.GetElapsedTime(now, until).TotalSeconds;
                return new SignInAdmission(false, Math.Max(1, (int)Math.Ceiling(seconds)));
            }

            MakeRoom(now, 3);
            Entry byName = Charge(nameKey, now);
            Entry pair = Charge(pairKey, now);
            Entry bySource = Charge(addressKey, now);
            bool pressed = byName.Failures > NameFailureCeiling;
            pair.BlockedUntil = now + Ticks(DelayAfter(pair.Failures, pressed ? 1 : PairFailuresBeforeDelay));
            bySource.BlockedUntil = now + Ticks(DelayAfter(bySource.Failures, AddressFailuresBeforeDelay));
            return new SignInAdmission(true, 0);
        }
    }

    /// <summary>
    /// The attempt that <see cref="Begin"/> let in had the right password: its source's failures
    /// for that name are forgotten, and the attempt itself is taken back from the other two counts.
    /// </summary>
    public void Succeeded(IPAddress? address, string? name)
    {
        string source = BucketOf(address);
        string who = NameKeyOf(name);
        lock (_gate)
        {
            _entries.Remove(new Key(Kind.Pair, source, who));
            TakeBack(new Key(Kind.Address, source, string.Empty), AddressFailuresBeforeDelay);
            TakeBack(new Key(Kind.Name, string.Empty, who), int.MaxValue);
        }
    }

    /// <summary>The source an address counts as: an IPv4 address itself, the first 64 bits of an IPv6 address, one for no address.</summary>
    internal static string BucketOf(IPAddress? address)
    {
        if (address is null)
        {
            return NoAddress;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        Span<byte> bytes = stackalloc byte[16];
        return address.TryWriteBytes(bytes, out _) ? Convert.ToHexString(bytes[..8]) : NoAddress;
    }

    /// <summary>The name as it is counted: without regard to case or the spaces around it, and of a bounded length.</summary>
    internal static string NameKeyOf(string? name)
    {
        ReadOnlySpan<char> trimmed = name.AsSpan().Trim();
        return trimmed.Length > AccountRules.MaxNameLength ? TooLongName : trimmed.ToString().ToUpperInvariant();
    }

    /// <summary>No wait before the failure numbered <paramref name="first"/>; from it on <see cref="FirstDelay"/>, doubled by every further failure, up to <see cref="MaxDelay"/>.</summary>
    private static TimeSpan DelayAfter(int failures, int first)
    {
        if (failures < first)
        {
            return TimeSpan.Zero;
        }

        // Past ten doublings the wait is the longest one whatever the first is; the shift must not overflow.
        int doublings = Math.Min(failures - first, 10);
        TimeSpan delay = FirstDelay * (1L << doublings);
        return delay < MaxDelay ? delay : MaxDelay;
    }

    private long Ticks(TimeSpan span) => (long)(span.TotalSeconds * time.TimestampFrequency);

    /// <summary>The count under a key, or null when there is none or it has been forgotten.</summary>
    private Entry? Live(Key key, long now)
    {
        if (!_entries.TryGetValue(key, out Entry? entry))
        {
            return null;
        }

        if (!IsForgotten(entry, now))
        {
            return entry;
        }

        _entries.Remove(key);
        return null;
    }

    private bool IsForgotten(Entry entry, long now) => time.GetElapsedTime(entry.LastFailure, now) >= Memory;

    private Entry Charge(Key key, long now)
    {
        Entry? entry = Live(key, now);
        if (entry is null)
        {
            entry = new Entry();
            _entries[key] = entry;
        }

        entry.Failures++;
        entry.LastFailure = now;
        return entry;
    }

    private void TakeBack(Key key, int failuresBeforeDelay)
    {
        if (!_entries.TryGetValue(key, out Entry? entry))
        {
            return;
        }

        entry.Failures--;
        if (entry.Failures <= 0)
        {
            _entries.Remove(key);
        }
        else if (entry.Failures < failuresBeforeDelay)
        {
            entry.BlockedUntil = 0;
        }
    }

    /// <summary>Makes sure <paramref name="needed"/> new counts fit under <see cref="MaxEntries"/>.</summary>
    private void MakeRoom(long now, int needed)
    {
        if (_entries.Count + needed <= MaxEntries)
        {
            return;
        }

        foreach (Key forgotten in _entries.Where(pair => IsForgotten(pair.Value, now)).Select(pair => pair.Key).ToList())
        {
            _entries.Remove(forgotten);
        }

        if (_entries.Count + needed <= MaxEntries)
        {
            return;
        }

        // Someone is trying many names or addresses. Their single failures go before a wait in force.
        List<Key> evicted =
        [
            .. _entries
                .OrderBy(pair => pair.Value.BlockedUntil > now)
                .ThenBy(pair => pair.Value.Failures)
                .ThenBy(pair => pair.Value.LastFailure)
                .Take(Math.Max(MaxEntries / 10, needed))
                .Select(pair => pair.Key),
        ];
        foreach (Key key in evicted)
        {
            _entries.Remove(key);
        }
    }

    private readonly record struct Key(Kind Kind, string Source, string Name);

    private sealed class Entry
    {
        public int Failures { get; set; }

        public long LastFailure { get; set; }

        public long BlockedUntil { get; set; }
    }
}
