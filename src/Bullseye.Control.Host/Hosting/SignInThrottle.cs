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
/// An attempt comes in one of two lanes. An attempt from a known browser (a browser in which the
/// right password of the named user was typed before; the caller says so, see
/// <c>AccountStore.KnownBrowserKey</c>) is counted under that browser and under nothing else. Every
/// other attempt is counted under its source, the client's address. Three counts are kept for sources:
/// </para>
/// <list type="bullet">
/// <item>
/// per source and name, remembered <see cref="PairMemory"/> after its last failure. The first four
/// failures cost nothing. From the fifth (<see cref="PairFailuresBeforeDelay"/>) each failure makes
/// that source wait before its next attempt at that name: <see cref="FirstDelay"/>, then twice as
/// long after every further failure, up to <see cref="MaxDelay"/> (30 s, 1, 2, 4, 8, 15, 15, …
/// minutes). A right password forgets the count.
/// </item>
/// <item>
/// per source, over all names, remembered <see cref="AddressMemory"/>, so that trying many names
/// does not get around the first count. From the twentieth failure
/// (<see cref="AddressFailuresBeforeDelay"/>) the source waits before its next attempt at any name,
/// on the same doubling schedule. It is forgotten sooner than the first count because several
/// people may share a source, and a day of their ordinary slips must not add up to a wait for all.
/// </item>
/// <item>
/// per name, over all sources and browsers, remembered <see cref="AddressMemory"/>. This one never
/// refuses anybody. Past <see cref="NameFailureCeiling"/> failures a source loses its four free
/// failures for that name: it waits from its first failure, on the same schedule. A guesser with
/// many addresses then has one guess per address and wait, not five. One failure every 29 minutes
/// keeps a name in that state; all it costs its owner is the four free slips.
/// </item>
/// </list>
/// <para>
/// A known browser has the first count only, per browser and name, with the same numbers: a browser
/// gives no more guesses than a source does. Neither the source's counts nor the name's state touch it.
/// </para>
/// <para>
/// So an attempt is refused only for what its own source, or its own browser, did. A right password
/// from a source that has not been failing is never refused because other sources failed. And where
/// the owner shares a source with a guesser (one IPv6 network, one NAT, a container bridge, a proxy
/// that is not declared), a right password from a browser the owner has signed in from before is
/// never refused for what the guesser does. What is left: a browser that has never signed in, on a
/// source it shares with a guesser, waits while the guessing lasts.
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
/// it turns out right (<see cref="Succeeded"/>) or was never checked (<see cref="Withdraw"/>), so
/// any number of attempts at the same moment get through only as far as one after another would. A
/// refused attempt is not counted and does not lengthen the wait. The caller must not check the
/// password of a refused attempt: that is what keeps the processor time a guesser can take bounded
/// per source.
/// </para>
/// <para>
/// Kept in memory, at most <see cref="MaxEntries"/> counts, each of a bounded size (a text that
/// cannot be an account's name shares one count with every other such text). When a new count finds
/// no room, the forgotten ones go first, and then a tenth of the rest: those not waiting before
/// those waiting, fewer failures before more, older before newer. A flood of names or addresses
/// thus pushes out its own single failures, not a wait in force. A restart forgets everything: the
/// worst that follows is that a guesser gets its free failures again.
/// </para>
/// <para>
/// Time is the clock's steady time, so a change of the wall clock neither ends nor lengthens a wait.
/// Threads: any.
/// </para>
/// </summary>
public sealed class SignInThrottle(TimeProvider time)
{
    /// <summary>The failure for one name from one source (or one known browser) that starts the waits.</summary>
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

    /// <summary>
    /// The count for a name from one source or browser is forgotten this long after its last
    /// failure. A day, so that pausing does not give a guesser its free failures back; it costs an
    /// honest user nothing, since a right password forgets the count at once.
    /// </summary>
    public static readonly TimeSpan PairMemory = TimeSpan.FromHours(24);

    /// <summary>The count for a source over all names, and the count for a name over all sources, are forgotten this long after their last failure.</summary>
    public static readonly TimeSpan AddressMemory = TimeSpan.FromMinutes(30);

    private const string NoAddress = "none";
    private const string NotAName = "\u0000not-a-name";

    // No clock is asked what its timestamps start at, so "not waiting" is the one value before all of them.
    private const long NotWaiting = long.MinValue;

    // The counts are kept by the names' comparison form, which needs text to be normalised: checked once, here.
    private readonly bool _normalises = AccountRules.RequireNormalisation();

    private readonly Lock _gate = new();
    private readonly Dictionary<Key, Entry> _entries = [];

    private enum Kind : byte
    {
        Pair,
        Browser,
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
    /// Asks whether an attempt may check its password now, and counts it if so. Afterwards call
    /// <see cref="Succeeded"/> when the password was right, <see cref="Withdraw"/> when it was not
    /// checked after all, and nothing when it was wrong.
    /// </summary>
    /// <param name="address">The client's address, or null when there is none.</param>
    /// <param name="name">The user name as it was typed.</param>
    /// <param name="knownBrowser">
    /// What <c>AccountStore.KnownBrowserKey</c> gave for the browser's token and this name, or null.
    /// Only that: a token nobody checked must never be passed here, or anyone could invent a lane.
    /// </param>
    public SignInAdmission Begin(IPAddress? address, string? name, string? knownBrowser = null)
    {
        Keys keys = KeysOf(address, name, knownBrowser);
        long now = time.GetTimestamp();
        lock (_gate)
        {
            long until = Live(keys.Pair, now)?.BlockedUntil ?? NotWaiting;
            if (keys.Address is { } addressKey)
            {
                until = Math.Max(until, Live(addressKey, now)?.BlockedUntil ?? NotWaiting);
            }

            if (until > now)
            {
                double seconds = time.GetElapsedTime(now, until).TotalSeconds;
                return new SignInAdmission(false, Math.Max(1, (int)Math.Ceiling(seconds)));
            }

            MakeRoom(now, 3);
            Entry byName = Charge(keys.Name, now);
            Entry pair = Charge(keys.Pair, now);

            // Only a source loses its free failures to a name under attack; a known browser keeps them.
            bool pressed = keys.Address is not null && byName.Failures > NameFailureCeiling;
            pair.BlockedUntil = WaitFrom(now, DelayAfter(pair.Failures, pressed ? 1 : PairFailuresBeforeDelay));
            if (keys.Address is { } charged)
            {
                Entry bySource = Charge(charged, now);
                bySource.BlockedUntil = WaitFrom(now, DelayAfter(bySource.Failures, AddressFailuresBeforeDelay));
            }

            return new SignInAdmission(true, 0);
        }
    }

    /// <summary>
    /// The attempt that <see cref="Begin"/> let in had the right password: the failures of its
    /// source (or browser) for that name are forgotten, and the attempt itself is taken back from
    /// the source's and the name's counts. Pass what was passed to <see cref="Begin"/>.
    /// </summary>
    public void Succeeded(IPAddress? address, string? name, string? knownBrowser = null)
    {
        Keys keys = KeysOf(address, name, knownBrowser);
        lock (_gate)
        {
            _entries.Remove(keys.Pair);
            TakeBackFromShared(keys);
        }
    }

    /// <summary>
    /// The attempt that <see cref="Begin"/> let in was not checked after all (the password checks
    /// were all busy): it is taken back from every count, as if it had not come. Pass what was
    /// passed to <see cref="Begin"/>.
    /// </summary>
    public void Withdraw(IPAddress? address, string? name, string? knownBrowser = null)
    {
        Keys keys = KeysOf(address, name, knownBrowser);
        lock (_gate)
        {
            TakeBack(keys.Pair);
            TakeBackFromShared(keys);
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

    /// <summary>
    /// The name as it is counted: the comparison form the account store looks a user up by
    /// (<see cref="AccountRules.NameKey"/>). Every text that cannot be a name shares one key.
    /// </summary>
    internal static string NameKeyOf(string? name) => AccountRules.NameKey(name) ?? NotAName;

    private static Keys KeysOf(IPAddress? address, string? name, string? knownBrowser)
    {
        string who = NameKeyOf(name);
        var nameKey = new Key(Kind.Name, string.Empty, who);
        if (knownBrowser is not null)
        {
            return new Keys(new Key(Kind.Browser, knownBrowser, who), null, nameKey);
        }

        string source = BucketOf(address);
        return new Keys(new Key(Kind.Pair, source, who), new Key(Kind.Address, source, string.Empty), nameKey);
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

    private static TimeSpan MemoryOf(Kind kind) => kind is Kind.Pair or Kind.Browser ? PairMemory : AddressMemory;

    private long WaitFrom(long now, TimeSpan delay) =>
        delay <= TimeSpan.Zero ? NotWaiting : now + (long)(delay.TotalSeconds * time.TimestampFrequency);

    /// <summary>The count under a key, or null when there is none or it has been forgotten.</summary>
    private Entry? Live(Key key, long now)
    {
        if (!_entries.TryGetValue(key, out Entry? entry))
        {
            return null;
        }

        if (!IsForgotten(key, entry, now))
        {
            return entry;
        }

        _entries.Remove(key);
        return null;
    }

    private bool IsForgotten(Key key, Entry entry, long now) => time.GetElapsedTime(entry.LastFailure, now) >= MemoryOf(key.Kind);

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

    private void TakeBackFromShared(Keys keys)
    {
        if (keys.Address is { } addressKey)
        {
            TakeBack(addressKey);
        }

        TakeBack(keys.Name);
    }

    /// <summary>
    /// Takes one attempt back from a count. The attempt was let in, so no wait was in force when it
    /// began; whatever wait the count has now was armed by an attempt that is being taken back or
    /// by one let in beside it, and it goes: an attempt that went well must leave nobody waiting.
    /// </summary>
    private void TakeBack(Key key)
    {
        if (!_entries.TryGetValue(key, out Entry? entry))
        {
            return;
        }

        entry.Failures--;
        entry.BlockedUntil = NotWaiting;
        if (entry.Failures <= 0)
        {
            _entries.Remove(key);
        }
    }

    /// <summary>Makes sure <paramref name="needed"/> new counts fit under <see cref="MaxEntries"/>.</summary>
    private void MakeRoom(long now, int needed)
    {
        if (_entries.Count + needed <= MaxEntries)
        {
            return;
        }

        foreach (Key forgotten in _entries.Where(pair => IsForgotten(pair.Key, pair.Value, now)).Select(pair => pair.Key).ToList())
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

    private readonly record struct Keys(Key Pair, Key? Address, Key Name);

    private sealed class Entry
    {
        public int Failures { get; set; }

        public long LastFailure { get; set; }

        public long BlockedUntil { get; set; } = NotWaiting;
    }
}
