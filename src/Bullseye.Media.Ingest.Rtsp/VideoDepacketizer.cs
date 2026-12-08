using System.Globalization;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Takes one completed access unit: its NAL units in order, without start codes, and the
/// RTP timestamp its packets carried. The list and the memory belong to the depacketizer
/// and are written over by the next packet, so they must be copied before the call returns.
/// </summary>
public delegate void AccessUnitCompleted(IReadOnlyList<ReadOnlyMemory<byte>> nalUnits, uint rtpTimestamp);

/// <summary>Why a depacketizer threw an access unit away.</summary>
public enum AccessUnitDiscard
{
    /// <summary>Nothing was thrown away yet.</summary>
    None,

    /// <summary>The unit would have held more bytes than the cap.</summary>
    TooLarge,

    /// <summary>A packet of the unit was lost, or came out of order.</summary>
    PacketLoss,

    /// <summary>A middle or end fragment came with no fragmented unit of its type open for it.</summary>
    OrphanFragment,

    /// <summary>A fragmented unit was still open when the access unit ended or something else arrived.</summary>
    UnfinishedFragment,

    /// <summary>A packet did not add up.</summary>
    MalformedPacket,

    /// <summary>A packet of a kind the driver does not read.</summary>
    UnsupportedPacket,

    /// <summary>The unit would have held more NAL units than any picture is cut into.</summary>
    TooManyUnits,

    /// <summary>
    /// The first access unit of the session did not begin with the first slice of its picture:
    /// the camera was in the middle of it when the session began.
    /// </summary>
    StartedInTheMiddle,

    /// <summary>
    /// The receiver of the units threw while it was given the access unit before this one, and
    /// the packet that began this one was lost with that.
    /// </summary>
    ReceiverFailed,

    /// <summary>
    /// A unit held 00 00 00, 00 00 01 or 00 00 02, which no NAL unit may: in an Annex B stream
    /// it would be cut in other places than the camera cut it.
    /// </summary>
    StartCodeInUnit,
}

/// <summary>What the first bytes of a NAL unit say about where it stands in its picture.</summary>
public enum SliceStart
{
    /// <summary>The unit is no slice: a parameter set, a message, a delimiter.</summary>
    NotASlice,

    /// <summary>A slice that begins its picture.</summary>
    First,

    /// <summary>A slice from further on in its picture.</summary>
    NotFirst,

    /// <summary>A slice, but the byte that says where it begins is not there yet.</summary>
    Unknown,
}

/// <summary>
/// Puts the RTP payloads of one video track together into access units. This class is the
/// part both codecs share: which packets belong to one access unit, the one buffer they
/// are collected in, and what is thrown away. The payload formats themselves are read by
/// <see cref="H264Depacketizer"/> and <see cref="H265Depacketizer"/>. No socket, no clock,
/// no logger: packets in, access units and counters out. Not thread-safe.
/// <para>
/// One access unit is ended by the marker bit or by a packet with another timestamp,
/// whichever comes first. On a stream that never sets the marker, a frame is therefore
/// delivered only when the next one starts, one frame interval late, and the last frame
/// before a pause or the end of the session is not delivered at all. Packets are
/// untrusted, so these hold whatever arrives:
/// </para>
/// <list type="bullet">
/// <item>The bytes held for the access unit in progress never pass the cap given at
/// construction, and the buffer is never larger than the cap. A unit that would pass it
/// is thrown away whole.</item>
/// <item>An access unit never has more than <see cref="MaxUnits"/> units, so
/// the lists that name them, and the start codes a consumer adds to each, are bounded too.
/// One with more is thrown away whole.</item>
/// <item>A fragment is appended only to a fragmented unit that a start fragment of the
/// same type opened in this access unit, with every packet since then received in order.
/// RTP sequence numbers show a loss; a packet that comes late or twice is dropped. After
/// sixteen such packets in a row the camera is taken to number anew and is followed; the
/// access unit that packet falls in is thrown away, and the next one is delivered again.</item>
/// <item>An access unit is handed over whole or not at all. After anything that makes it
/// incomplete (a loss, an orphan fragment, a malformed or unsupported packet, the cap)
/// its packets are ignored until one begins the next access unit: a new timestamp, or
/// the packet after a marker.</item>
/// <item>When packets were lost just before an access unit, the lost ones may have been
/// whole access units or the beginning of this one. Its first slice tells: it must say that
/// it is the first slice of its picture, or the access unit is thrown away. Units that are
/// no slices may stand before it. The first access unit of a session is held to the same:
/// what the camera sent before the session began is as unknown as what was lost.</item>
/// <item>The bytes handed over are exactly bytes copied from packets of that access
/// unit. The buffer is used again for the next one, but a handed-over unit only ever
/// spans bytes written for it.</item>
/// <item>No unit handed over holds 00 00 00, 00 00 01 or 00 00 02
/// (<see cref="NalUnits.HasStartCodeEmulation"/>): the consumer puts start codes between the
/// units and copies them as they are, so such a unit would be split there in other places.
/// The access unit of a unit that holds one is thrown away, also when the sequence only comes
/// about where two fragments are joined. 00 00 03 passes. Zero bytes at the end of a unit are
/// not such a sequence: they are padding a byte stream may have behind a unit, which some
/// packetizers leave on it, and are cut off before anything else is done with the unit. A
/// whole unit is cut before it is counted against the two caps; a fragmented one when its last
/// fragment has come, so until then its padding counts against the byte cap. Each unit is
/// looked through once, when it is whole.</item>
/// <item>A packet with no payload is skipped: it is counted and its sequence number is
/// followed, and nothing else of it is looked at.</item>
/// <item><see cref="Push"/> throws for no payload; only an exception thrown by the
/// receiver of the units passes through it. When that happens while a packet with a new
/// timestamp hands over the access unit before it, that packet is lost, and the access
/// unit it began is thrown away and counted.</item>
/// </list>
/// </summary>
public abstract class VideoDepacketizer
{
    /// <summary>
    /// The fewest NAL units any access unit may hold, whatever the byte cap. See <see cref="UnitLimitFor"/>.
    /// </summary>
    public const int FewestUnitsAllowed = 4096;

    /// <summary>The bytes of cap that allow one more unit, above <see cref="FewestUnitsAllowed"/>.</summary>
    public const int CapBytesPerUnit = 1024;

    /// <summary>
    /// The entries the two unit lists are cut back to. A list that an access unit grew past
    /// this is cut back only once an access unit ends that needed less than a quarter of it (or
    /// one is thrown away). Until then it stays as large as its largest access unit made it, by
    /// design: a stream whose pictures all have many units must not allocate its lists anew for
    /// each. So between access units the lists hold up to 24 bytes for each of
    /// <see cref="MaxUnits"/> entries, and 24 times this number only after an ordinary one.
    /// </summary>
    public const int UnitEntriesKept = 256;

    private const int FirstBufferBytes = 64 * 1024;

    /// <summary>
    /// A packet numbered behind the last one came late or twice and is dropped. This many of
    /// them in a row are no stragglers: the camera began its numbering anew, and is followed.
    /// </summary>
    private const int LatePacketsBeforeFollowing = 16;

    private readonly int _maxBytes;
    private readonly AccessUnitCompleted _completed;
    private readonly List<(int Offset, int Length)> _units = [];
    private readonly List<ReadOnlyMemory<byte>> _handedOver = [];

    private byte[] _buffer = [];
    private int _used;
    private bool _hasSequence;
    private ushort _lastSequence;
    private int _lateInARow;

    // What the sequence numbers showed at packets without payload, for the next packet that has one.
    private bool _lostBeforeEmpty;
    private bool _renumberedBeforeEmpty;

    // An access unit is open from its first packet until its marker or the next timestamp.
    // A broken one is open too: it has been thrown away and its remaining packets are ignored.
    private bool _open;
    private bool _broken;
    private uint _timestamp;

    // The timestamp of the access unit thrown away last, while nothing was handed over since.
    private bool _lastEndedThrownAway;
    private uint _thrownAwayTimestamp;

    // Set while an access unit that began after a loss, or began the session, has not shown the
    // first slice of its picture; and what to call it when it turns out to have none.
    private bool _firstSliceWanted;
    private AccessUnitDiscard _missingBeginning;

    // Whether any access unit was opened yet. What came before the first one is as unknown as
    // what was lost in a gap: the camera may have been in the middle of a frame.
    private bool _begun;
    private bool _fragmentOpen;
    private int _fragmentType;
    private int _fragmentStart;

    // Packets with payload taken so far, and the one before this: the header bytes of each, for
    // the first fragment that comes without its start.
    private long _packets;
    private readonly byte[] _headerBefore = new byte[3];
    private int _headerBeforeLength;
    private readonly byte[] _header = new byte[3];
    private int _headerLength;

    // The whole unit the last single unit packet added, which fragments of its type that follow
    // at once carry on (see AddToFragment).
    private long _singleUnitPacket = -1;
    private int _singleUnitType;
    private int _singleUnitStart;
    private int _singleUnitTrimmed;

    /// <param name="maxAccessUnitBytes">The most bytes one access unit may hold while its packets are collected.</param>
    /// <param name="completed">Called with every completed access unit, from inside <see cref="Push"/>.</param>
    protected VideoDepacketizer(int maxAccessUnitBytes, AccessUnitCompleted completed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAccessUnitBytes, 1);
        ArgumentNullException.ThrowIfNull(completed);
        _maxBytes = maxAccessUnitBytes;
        MaxUnits = UnitLimitFor(maxAccessUnitBytes);
        _completed = completed;
    }

    /// <summary>The most NAL units one access unit may hold here: <see cref="UnitLimitFor"/> of the byte cap.</summary>
    public int MaxUnits { get; }

    /// <summary>The bytes held for the access unit in progress, a fragmented unit that is still open included.</summary>
    public int HeldBytes => _used;

    /// <summary>The most bytes ever held at once, measured as each piece is taken in. Never more than the cap.</summary>
    public int MostHeldBytes { get; private set; }

    /// <summary>The size of the buffer the units are collected in. Never more than the cap.</summary>
    public int BufferCapacity => _buffer.Length;

    /// <summary>
    /// The entries allocated in the larger of the two lists that name the units of an access
    /// unit. Never more than <see cref="MaxUnits"/>.
    /// </summary>
    public int UnitListCapacity => Math.Max(_units.Capacity, _handedOver.Capacity);

    /// <summary>Access units handed over.</summary>
    public long CompletedAccessUnits { get; private set; }

    /// <summary>
    /// Access units thrown away, for any reason. Access units, not packets: packets thrown away
    /// one after the other under one timestamp are one access unit, also when markers stand between them.
    /// </summary>
    public long DiscardedAccessUnits { get; private set; }

    private readonly long[] _discardsByReason = new long[Enum.GetValues<AccessUnitDiscard>().Length];

    /// <summary>Access units thrown away for the given reason, counted as <see cref="DiscardedAccessUnits"/> counts them.</summary>
    public long DiscardsFor(AccessUnitDiscard reason) => _discardsByReason[(int)reason];

    /// <summary>Access units thrown away because they would have passed the cap.</summary>
    public long OversizedAccessUnits { get; private set; }

    /// <summary>Packets dropped because they do not add up or break the payload format.</summary>
    public long MalformedPackets { get; private set; }

    /// <summary>
    /// Units that held a sequence no NAL unit may hold (<see cref="AccessUnitDiscard.StartCodeInUnit"/>).
    /// Counted here only, not in <see cref="MalformedPackets"/>: the packets were well formed.
    /// </summary>
    public long StartCodeUnits { get; private set; }

    /// <summary>Packets dropped because they are of a kind this depacketizer does not read.</summary>
    public long UnsupportedPackets { get; private set; }

    /// <summary>Middle and end fragments dropped because no unit of their type was open.</summary>
    public long OrphanFragments { get; private set; }

    /// <summary>
    /// The first header bytes of the first fragment without a start and of the packet before it, as hex
    /// ("62 01 01 after 42 01 01"), or null while none came. Headers only: no picture data.
    /// </summary>
    public string? FirstOrphanHeaders { get; private set; }

    /// <summary>Units begun in a single unit packet and carried on by fragments without a start (see <see cref="TookSingleUnit"/>).</summary>
    public long SingleUnitsCarriedOn { get; private set; }

    /// <summary>Times the sequence numbers showed that packets were lost.</summary>
    public long SequenceGaps { get; private set; }

    /// <summary>Packets dropped because they came late or twice.</summary>
    public long LatePackets { get; private set; }

    /// <summary>Packets with no payload, such as packets of nothing but padding. They are skipped.</summary>
    public long EmptyPackets { get; private set; }

    /// <summary>Packets ignored because the access unit they belong to had already been thrown away.</summary>
    public long IgnoredPackets { get; private set; }

    /// <summary>Why the last access unit was thrown away.</summary>
    public AccessUnitDiscard LastDiscard { get; private set; }

    /// <summary>
    /// The most NAL units one access unit may hold under a byte cap. The byte cap alone does
    /// not bound memory: every unit also costs an entry in two lists here (24 bytes) and four
    /// bytes of start code in the frame that is built from it, so a flood of one-byte units
    /// would cost many times the cap. The limit is one unit per 1024 bytes of cap, and never
    /// under 4096, so with N for the limit and C for the cap the lists cost 24 N and the start
    /// codes 4 N, at most C / 36 together once the cap is above 4 MiB (and 112 KiB below that).
    /// <para>
    /// It must not refuse a real frame that fits the byte cap. The frame with the most units
    /// for its bytes is one whose encoder cuts its slices to the size of a packet, about 1400
    /// bytes: it needs C / 1400 units, fewer than C / 1024, so it reaches the byte cap first.
    /// The floor covers small caps: H.265 permits at most 600 slice segments in a picture
    /// (Table A.6, any level), and a slice per row of macroblocks is 270 for 4320 lines.
    /// </para>
    /// </summary>
    public static int UnitLimitFor(int maxAccessUnitBytes) =>
        Math.Max(FewestUnitsAllowed, maxAccessUnitBytes / CapBytesPerUnit);

    /// <summary>The depacketizer for a codec.</summary>
    /// <param name="codec">The codec of the track.</param>
    /// <param name="decodingOrderNumbers">H.265 only: the description says packets carry decoding order numbers.</param>
    /// <param name="maxAccessUnitBytes">The most bytes one access unit may hold.</param>
    /// <param name="completed">Called with every completed access unit.</param>
    public static VideoDepacketizer Create(VideoCodec codec, bool decodingOrderNumbers, int maxAccessUnitBytes, AccessUnitCompleted completed) =>
        codec == VideoCodec.H264
            ? new H264Depacketizer(maxAccessUnitBytes, completed)
            : new H265Depacketizer(decodingOrderNumbers, maxAccessUnitBytes, completed);

    /// <summary>
    /// Takes the payload of one RTP packet with the three header fields that matter here.
    /// A completed access unit is handed over before this returns.
    /// </summary>
    public void Push(ushort sequenceNumber, uint timestamp, bool marker, ReadOnlySpan<byte> payload)
    {
        if (!InOrder(sequenceNumber, out bool lostBefore, out bool renumbered))
        {
            return;
        }

        if (payload.IsEmpty)
        {
            // Nothing but padding, as some senders use to fill their bit rate. It carries nothing of
            // any access unit, so its timestamp and marker begin and end none; only its number counts,
            // and what the numbers showed at it is kept for the packet that follows.
            EmptyPackets++;
            _lostBeforeEmpty |= lostBefore;
            _renumberedBeforeEmpty |= renumbered;
            return;
        }

        _packets++;
        _header.AsSpan(0, _headerLength).CopyTo(_headerBefore);
        _headerBeforeLength = _headerLength;
        _headerLength = Math.Min(_header.Length, payload.Length);
        payload[.._headerLength].CopyTo(_header);

        lostBefore |= _lostBeforeEmpty;
        renumbered |= _renumberedBeforeEmpty;
        _lostBeforeEmpty = false;
        _renumberedBeforeEmpty = false;

        if (_open && timestamp != _timestamp)
        {
            // A new timestamp ends the access unit whose marker never came.
            if (!_broken)
            {
                if (lostBefore)
                {
                    // Its last packets may be among the lost ones.
                    Discard(AccessUnitDiscard.PacketLoss);
                }
                else if (_fragmentOpen)
                {
                    Discard(AccessUnitDiscard.UnfinishedFragment);
                }
            }

            _open = false;
            if (!_broken)
            {
                bool handedOver = false;
                try
                {
                    HandOver();
                    handedOver = true;
                }
                finally
                {
                    if (!handedOver)
                    {
                        // The receiver threw, and this packet will not be taken: the access unit it
                        // begins has lost it. That one is opened as given up, so that its other
                        // packets are not handed over as if they were all of it.
                        _open = !marker;
                        _timestamp = timestamp;
                        Discard(AccessUnitDiscard.ReceiverFailed);
                        IgnoredPackets++;
                    }
                }
            }
        }
        else if (_open && lostBefore && !_broken)
        {
            Discard(AccessUnitDiscard.PacketLoss);
        }

        if (!_open)
        {
            // A loss just before this packet may have taken whole access units or the beginning of
            // this one. The packet does not tell them apart; the first slice of the access unit will.
            _open = true;
            _broken = false;
            _timestamp = timestamp;
            _firstSliceWanted = lostBefore || !_begun;
            _missingBeginning = _begun ? AccessUnitDiscard.PacketLoss : AccessUnitDiscard.StartedInTheMiddle;
            _begun = true;
        }

        if (renumbered && !_broken)
        {
            // This packet is followed only because many before it looked late. They were dropped,
            // and any of them may have belonged to this access unit, whatever its first slice says;
            // if they were copies of one packet, this is one more copy. It is given up, and the
            // next access unit, which begins under the new numbering, is the first to be trusted.
            Discard(AccessUnitDiscard.PacketLoss);
        }

        if (_broken)
        {
            IgnoredPackets++;
        }
        else
        {
            Take(payload);
        }

        if (marker)
        {
            if (!_broken && _fragmentOpen)
            {
                Discard(AccessUnitDiscard.UnfinishedFragment);
            }

            _open = false;
            if (!_broken)
            {
                HandOver();
            }
        }
    }

    /// <summary>
    /// Reads one payload of the codec's format and passes what it holds to <see cref="AddUnit"/>,
    /// <see cref="OpenFragment"/> and <see cref="AddToFragment"/>, or drops it. Every length it
    /// reads from the payload must be checked against the payload before it is used.
    /// </summary>
    protected abstract void Take(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Reads from the beginning of a NAL unit, header included, whether it is a slice and
    /// whether that slice is the first of its picture. <paramref name="unit"/> may be only
    /// the beginning of the unit, and may be shorter than the header.
    /// </summary>
    protected abstract SliceStart StartOfSlice(ReadOnlySpan<byte> unit);

    /// <summary>
    /// Adds one whole NAL unit, given in two pieces so that a header can be put in front of
    /// data without a copy. Returns false when the access unit was thrown away instead.
    /// </summary>
    protected bool AddUnit(ReadOnlySpan<byte> head, ReadOnlySpan<byte> rest)
    {
        if (_broken)
        {
            return false;
        }

        if (_fragmentOpen)
        {
            Discard(AccessUnitDiscard.UnfinishedFragment);
            return false;
        }

        // Padding first, so that it counts against no cap.
        rest = WithoutPadding(rest);
        if (rest.IsEmpty)
        {
            head = WithoutPadding(head);
            if (head.IsEmpty)
            {
                DropMalformed();
                return false;
            }
        }

        if (!RoomForUnit() || !Reserve(head.Length + rest.Length))
        {
            return false;
        }

        int start = _used;
        Write(head);
        Write(rest);
        if (HoldsStartCode(start) || !BeginsWhereItShould(start, whole: true))
        {
            return false;
        }

        _units.Add((start, _used - start));
        return true;
    }

    /// <summary>Begins a fragmented unit with its rebuilt header and the data of its start fragment.</summary>
    protected void OpenFragment(int type, ReadOnlySpan<byte> header, ReadOnlySpan<byte> data)
    {
        if (_broken)
        {
            return;
        }

        if (_fragmentOpen)
        {
            // The unit before it never ended.
            Discard(AccessUnitDiscard.UnfinishedFragment);
            return;
        }

        if (!RoomForUnit() || !Reserve(header.Length + data.Length))
        {
            return;
        }

        _fragmentOpen = true;
        _fragmentType = type;
        _fragmentStart = _used;
        Write(header);
        Write(data);
        BeginsWhereItShould(_fragmentStart, whole: false);
    }

    /// <summary>The type of the fragmented unit that is open, or null when none is.</summary>
    protected int? OpenFragmentType => _fragmentOpen && !_broken ? _fragmentType : null;

    /// <summary>Later fragments that gave the type of their open unit one bit up, as a unit header has it, and were taken.</summary>
    public long ShiftedFragmentTypes { get; protected set; }

    /// <summary>
    /// Appends a middle or end fragment to the open unit. Without an open unit of the same
    /// type the fragment belongs to nothing, and the access unit it came in cannot be whole.
    /// </summary>
    protected void AddToFragment(int type, ReadOnlySpan<byte> data, bool last)
    {
        if (_broken)
        {
            return;
        }

        if (!_fragmentOpen)
        {
            if (!CarryOnSingleUnit(type))
            {
                Orphan();
                return;
            }

            if (_broken)
            {
                return;
            }
        }

        if (type != _fragmentType)
        {
            Orphan();
            return;
        }

        if (!Reserve(data.Length))
        {
            return;
        }

        Write(data);
        if (!last)
        {
            BeginsWhereItShould(_fragmentStart, whole: false);
            return;
        }

        // The unit is whole: its padding goes, whichever fragments brought it, and what is left is
        // looked through once. Its rebuilt header is never zero, so something is always left.
        _used = _fragmentStart + WithoutPadding(_buffer.AsSpan(_fragmentStart, _used - _fragmentStart)).Length;
        if (!HoldsStartCode(_fragmentStart) && BeginsWhereItShould(_fragmentStart, whole: true))
        {
            _fragmentOpen = false;
            _units.Add((_fragmentStart, _used - _fragmentStart));
        }
    }

    /// <summary>
    /// Says that the unit the single unit packet just taken added was whole as far as it goes: a
    /// fragment of its type that comes in the very next packet, with no start of its own, carries it on.
    /// <paramref name="length"/> is the unit's length as the packet carried it: the zero bytes that
    /// ended the packet were taken off as padding, and belong to the unit again if it is carried on.
    /// </summary>
    protected void TookSingleUnit(int type, int length)
    {
        if (_broken || _units.Count == 0)
        {
            return;
        }

        (int start, int kept) = _units[^1];
        _singleUnitPacket = _packets;
        _singleUnitType = type;
        _singleUnitStart = start;
        _singleUnitTrimmed = length - kept;
    }

    /// <summary>
    /// Some cameras send the beginning of a long unit as a single unit packet, under the unit's own
    /// header, and only the rest as fragments, none marked as the start. A fragment that comes right
    /// after such a packet, with its type and nothing between them, reopens that unit to carry it on.
    /// </summary>
    private bool CarryOnSingleUnit(int type)
    {
        if (_singleUnitPacket != _packets - 1 || _singleUnitType != type || _units.Count == 0)
        {
            return false;
        }

        (int start, int length) = _units[^1];
        if (start != _singleUnitStart || start + length != _used)
        {
            return false;
        }

        _units.RemoveAt(_units.Count - 1);
        _fragmentOpen = true;
        _fragmentType = type;
        _fragmentStart = start;
        SingleUnitsCarriedOn++;

        // The zeros that ended the packet were not padding: the unit goes on after them. Without room for
        // them the access unit is thrown away as too large, as any other piece would make it.
        if (_singleUnitTrimmed > 0 && Reserve(_singleUnitTrimmed))
        {
            Write(new byte[_singleUnitTrimmed]);
        }

        return true;
    }

    private void Orphan()
    {
        OrphanFragments++;
        FirstOrphanHeaders ??= $"{Hex(_header.AsSpan(0, _headerLength))} after {Hex(_headerBefore.AsSpan(0, _headerBeforeLength))}";
        Discard(AccessUnitDiscard.OrphanFragment);
    }

    private static string Hex(ReadOnlySpan<byte> bytes)
    {
        var parts = new string[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            parts[i] = bytes[i].ToString("X2", CultureInfo.InvariantCulture);
        }

        return string.Join(' ', parts);
    }

    /// <summary>Drops a packet that does not add up, and the access unit it would have been part of.</summary>
    protected void DropMalformed()
    {
        MalformedPackets++;
        Discard(AccessUnitDiscard.MalformedPacket);
    }

    /// <summary>Drops a packet of a kind that is not read, and the access unit it would have been part of.</summary>
    protected void DropUnsupported()
    {
        UnsupportedPackets++;
        Discard(AccessUnitDiscard.UnsupportedPacket);
    }

    /// <summary>
    /// Follows the sequence numbers. Returns false for a packet that came late or twice, which
    /// is dropped. <paramref name="lostBefore"/> is true when packets are missing before this one.
    /// <paramref name="renumbered"/> is true when this packet looks late as well, and is taken
    /// only because so many did that the camera must have begun its numbering anew.
    /// </summary>
    private bool InOrder(ushort sequenceNumber, out bool lostBefore, out bool renumbered)
    {
        lostBefore = false;
        renumbered = false;
        if (_hasSequence)
        {
            // The difference wraps with the numbers: 65535 is followed by 0.
            ushort step = unchecked((ushort)(sequenceNumber - _lastSequence));
            if (step == 0 || step >= 0x8000)
            {
                if (++_lateInARow < LatePacketsBeforeFollowing)
                {
                    LatePackets++;
                    return false;
                }

                lostBefore = true;
                renumbered = true;
            }
            else if (step != 1)
            {
                lostBefore = true;
            }
        }

        if (lostBefore)
        {
            SequenceGaps++;
        }

        _hasSequence = true;
        _lastSequence = sequenceNumber;
        _lateInARow = 0;
        return true;
    }

    /// <summary>
    /// Looks at the unit that begins at <paramref name="start"/> in the buffer, for an access
    /// unit that began after a loss or began the session: its first slice must be the first slice of its picture,
    /// or what was lost was the beginning of this access unit, which is then thrown away.
    /// Returns false when it was. A piece of a fragmented unit that does not yet reach the
    /// byte that tells is waited for; a whole unit that does not reach it is no first slice.
    /// </summary>
    private bool BeginsWhereItShould(int start, bool whole)
    {
        if (!_firstSliceWanted)
        {
            return true;
        }

        SliceStart slice = StartOfSlice(_buffer.AsSpan(start, _used - start));
        if (slice == SliceStart.NotASlice || (slice == SliceStart.Unknown && !whole))
        {
            return true;
        }

        if (slice == SliceStart.First)
        {
            _firstSliceWanted = false;
            return true;
        }

        Discard(_missingBeginning);
        return false;
    }

    /// <summary>The bytes without the zero bytes at their end.</summary>
    private static ReadOnlySpan<byte> WithoutPadding(ReadOnlySpan<byte> bytes) =>
        bytes[..(bytes.LastIndexOfAnyExcept((byte)0) + 1)];

    /// <summary>
    /// Looks through the whole unit that begins at <paramref name="unitStart"/> and ends where
    /// the held bytes end, its padding already cut off, for a sequence no unit may hold, and
    /// throws the access unit away when there is one. Never bytes of the unit before: a
    /// sequence may come about where two fragments are joined, but not where two units meet.
    /// </summary>
    private bool HoldsStartCode(int unitStart)
    {
        if (!NalUnits.HasStartCodeEmulation(_buffer.AsSpan(unitStart, _used - unitStart)))
        {
            return false;
        }

        StartCodeUnits++;
        Discard(AccessUnitDiscard.StartCodeInUnit);
        return true;
    }

    /// <summary>
    /// Whether the access unit may get one more unit. A fragmented unit is counted when it is
    /// begun, so the units listed are never more than <see cref="MaxUnits"/>.
    /// </summary>
    private bool RoomForUnit()
    {
        if (_units.Count < MaxUnits)
        {
            return true;
        }

        Discard(AccessUnitDiscard.TooManyUnits);
        return false;
    }

    /// <summary>Makes room for <paramref name="count"/> more bytes, or throws the access unit away when that would pass the cap.</summary>
    private bool Reserve(int count)
    {
        if (count > _maxBytes - _used)
        {
            Discard(AccessUnitDiscard.TooLarge);
            return false;
        }

        int needed = _used + count;
        if (needed > _buffer.Length)
        {
            // Grown for bytes that are here to be copied, never for a length a packet claims.
            long doubled = Math.Max(2L * _buffer.Length, FirstBufferBytes);
            var larger = new byte[(int)Math.Min(_maxBytes, Math.Max(needed, doubled))];
            _buffer.AsSpan(0, _used).CopyTo(larger);
            _buffer = larger;
        }

        return true;
    }

    private void Write(ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(_buffer.AsSpan(_used));
        _used += bytes.Length;
        MostHeldBytes = Math.Max(MostHeldBytes, _used);
    }

    private void Discard(AccessUnitDiscard reason)
    {
        // A marker ends an access unit here, and the packet after it begins another. Packets of one
        // frame that each carry a marker (orphan fragments, copies of one packet) would so be counted
        // as a frame each. The timestamp names the frame: what is thrown away at the timestamp of the
        // last thing thrown away, with nothing handed over in between, is more of the same access unit.
        if (!_lastEndedThrownAway || _thrownAwayTimestamp != _timestamp)
        {
            DiscardedAccessUnits++;
            _discardsByReason[(int)reason]++;
            if (reason == AccessUnitDiscard.TooLarge)
            {
                OversizedAccessUnits++;
            }
        }

        _lastEndedThrownAway = true;
        _thrownAwayTimestamp = _timestamp;
        LastDiscard = reason;
        _broken = true;
        Forget();

        // Thrown away is rare, and what was thrown away may be what grew the list.
        Trim(_units, 0);
    }

    /// <summary>
    /// Gives back the room of a list that an unusual access unit grew, once an access unit of
    /// <paramref name="used"/> entries shows that it is not needed. A stream whose every picture
    /// has many units keeps its lists, so nothing is allocated per access unit.
    /// </summary>
    private static void Trim<T>(List<T> list, int used)
    {
        if (list.Capacity > UnitEntriesKept && list.Capacity / 4 > used)
        {
            list.Clear();
            list.Capacity = UnitEntriesKept;
        }
    }

    private void Forget()
    {
        _used = 0;
        _units.Clear();
        _fragmentOpen = false;
    }

    /// <summary>Hands the collected units over. The state is already that of "nothing held" when the receiver runs.</summary>
    private void HandOver()
    {
        if (_units.Count == 0)
        {
            return;
        }

        int count = _units.Count;
        foreach ((int offset, int length) in _units)
        {
            _handedOver.Add(_buffer.AsMemory(offset, length));
        }

        uint timestamp = _timestamp;
        Forget();
        CompletedAccessUnits++;
        _lastEndedThrownAway = false;
        try
        {
            _completed(_handedOver, timestamp);
        }
        finally
        {
            // The list is emptied whatever the receiver did, so that it names no buffer: a buffer
            // that has been replaced by a larger one would otherwise stay reachable through it.
            _handedOver.Clear();
            Trim(_units, count);
            Trim(_handedOver, count);
        }
    }
}
