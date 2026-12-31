using System.Diagnostics;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// The reads of the event log that programs may have at once, for all of them together: the list, and what changed since a cursor. One answer
/// may read up to <see cref="IntegrationApi.MostRead"/> changes, and each program may ask again and again with nobody watching. The app and
/// the recorder write and read the same log, and do not stand in this line.
/// <para>
/// A stream that is not live yet stands in a line of its own: it may have the whole log to read, and where its token may see nothing of it,
/// no send makes it wait in between. So one page is read at a time for all such streams, and who has read one goes to the end of the line. It
/// takes none of the turns of the lists, which a few long walks would else hold up; and it waits without a limit, because there is no answer
/// in which a stream could be told to come back.
/// </para>
/// <para>
/// A live stream stands in no line: what is live must not wait behind programs that read what is past, and it reads only what has just
/// changed. One event by its id is a single look-up, and needs no turn either.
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
    private readonly Places _catchUps = new(1, Timeout.InfiniteTimeSpan, time);

    /// <summary>How many wait for their turn.</summary>
    public int Waiting => _places.Waiting;

    /// <summary>How many streams wait to read a page of what their programs missed.</summary>
    public int WaitingToCatchUp => _catchUps.Waiting;

    public void Dispose()
    {
        _places.Dispose();
        _catchUps.Dispose();
    }

    /// <summary>A turn, to be disposed when everything is read; null when none came in time.</summary>
    public Task<IDisposable?> EnterAsync(CancellationToken cancellation) => _places.EnterAsync(cancellation);

    /// <summary>The turn of a stream that is not live yet, for one page: to be disposed as soon as the page is read, before any of it is sent.</summary>
    public async Task<IDisposable> EnterCatchUpAsync(CancellationToken cancellation) =>
        await _catchUps.EnterAsync(cancellation).ConfigureAwait(false) ?? throw new UnreachableException("A wait without a limit ended without a turn.");
}
