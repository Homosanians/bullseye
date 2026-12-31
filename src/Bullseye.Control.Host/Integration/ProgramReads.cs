using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// The reads of the event log that programs may have at once, for all of them together: the list, and what changed since a cursor. One answer
/// may read up to <see cref="IntegrationApi.MostRead"/> changes, and each program may ask again and again with nobody watching. The app and
/// the recorder write and read the same log, and do not stand in this line.
/// <para>
/// Nor does the stream: what is live must not wait behind programs that ask for lists. It holds little itself, for it reads one small page at
/// a time, waits until the program has taken each event of it, and a token has only a few streams. One event by its id is a single look-up,
/// and needs no turn either.
/// </para>
/// <para>
/// No setting: a list takes a moment, so nobody notices the line until something asks far too much, and more at once would only make each of
/// them slower. Threads: any.
/// </para>
/// </summary>
public sealed class ProgramReads(TimeProvider time) : IDisposable
{
    public const int AtOnce = 2;

    /// <summary>How long a program waits for its turn before it is told to come back.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly Places _places = new(AtOnce, Patience, time);

    /// <summary>How many wait for their turn.</summary>
    public int Waiting => _places.Waiting;

    public void Dispose() => _places.Dispose();

    /// <summary>A turn, to be disposed when everything is read; null when none came in time.</summary>
    public Task<IDisposable?> EnterAsync(CancellationToken cancellation) => _places.EnterAsync(cancellation);
}
