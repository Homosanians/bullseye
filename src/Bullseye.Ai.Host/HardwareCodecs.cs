using Bullseye.Ai.Decode;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// What the codec probe (<see cref="HardwareCodecProbe"/>) found, for the status. The probe runs once, in the background, so a
/// slow or stuck driver never holds up the start; until it is done the status reports no codecs ("not measured yet"). A probe
/// that throws, or that is not done within its bound, is logged once and leaves the codecs not reported for this run.
/// </summary>
public sealed class HardwareCodecs
{
    private const int Pending = 0;
    private const int Settled = 1;

    private IReadOnlyList<CodecDecode>? _found;
    private int _state;

    /// <summary>What the probe found; null while it runs, or when it threw, timed out or could not measure.</summary>
    public IReadOnlyList<CodecDecode>? Found => Volatile.Read(ref _found);

    /// <summary>Codecs already known: for tests, and for a host that probes nothing.</summary>
    public static HardwareCodecs Of(IReadOnlyList<CodecDecode>? found)
    {
        var codecs = new HardwareCodecs { _state = Settled };
        Volatile.Write(ref codecs._found, found);
        return codecs;
    }

    /// <summary>Runs <paramref name="probe"/> on the thread pool; returns at once. The task ends when the probe settles, its bound included.</summary>
    public Task Start(Func<IReadOnlyList<CodecDecode>?> probe, TimeSpan bound, TimeProvider time, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        Task<IReadOnlyList<CodecDecode>?> probing = Task.Run(probe);
        return Settle(probing, bound, time, logger);
    }

    private async Task Settle(Task<IReadOnlyList<CodecDecode>?> probing, TimeSpan bound, TimeProvider time, ILogger logger)
    {
        IReadOnlyList<CodecDecode>? found;
        try
        {
            found = await probing.WaitAsync(bound, time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The probe may still finish; what it finds then is not used, so the status does not change under the page.
            if (Interlocked.Exchange(ref _state, Settled) == Pending)
            {
                AiLog.CodecProbeTimedOut(logger, bound.TotalSeconds);
            }

            return;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (Interlocked.Exchange(ref _state, Settled) == Pending)
            {
                AiLog.CodecProbeFailed(logger, error.GetType().Name, error.Message);
            }

            return;
        }

        if (Interlocked.Exchange(ref _state, Settled) != Pending)
        {
            return;
        }

        Volatile.Write(ref _found, found);
        if (found is not null)
        {
            string said = string.Join(", ", found.Select(codec => codec.Codec + (codec.Hardware ? " yes" : " no")));
            AiLog.HardwareCodecs(logger, said);
        }
    }
}
