namespace Bullseye.Contracts.Ai;

/// <summary>
/// What both ends of <c>RunReplay</c> agree on about a replay before its first footage (review of PR 449). The AI host says a word
/// (<c>ReplayProgress</c>) as soon as it takes the replay, and again every <see cref="ProgressEvery"/> until the first footage goes out;
/// the control host fails a replay that went <see cref="ProgressSilence"/> without a word before its first footage, from the start, as
/// one that did not start, so a hung AI host never shows a wait for ever.
/// </summary>
public static class ReplayLimits
{
    /// <summary>How often the AI host repeats what a replay waits for.</summary>
    public static readonly TimeSpan ProgressEvery = TimeSpan.FromSeconds(5);

    /// <summary>How many repeats in a row may be missed before the control host gives the replay up.</summary>
    public const int ProgressMissed = 3;

    /// <summary>The longest silence before the first footage, once the AI host has said what it waits for.</summary>
    public static TimeSpan ProgressSilence => ProgressEvery * ProgressMissed;
}
