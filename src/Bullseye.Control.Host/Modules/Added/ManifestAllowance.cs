namespace Bullseye.Control.Host.Modules.Added;

/// <summary>How often a module may change what it says of itself.</summary>
internal sealed class ManifestAllowance(TimeProvider time)
{
    public const int AtOnce = 10;

    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    public TimeSpan? Take(long number) => time is null ? TimeSpan.FromTicks(number) : null;
}
