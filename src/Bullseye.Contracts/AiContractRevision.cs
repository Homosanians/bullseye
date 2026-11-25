namespace Bullseye.Contracts.Ai;

/// <summary>
/// Which revision of <c>ai_host.proto</c> this build speaks. It is published in each release's <c>release.json</c>
/// (<c>contracts.aiHost</c>), so that an AI host in another container or on another machine, or a later fleet manager, can tell
/// whether it fits a control host without comparing version strings. Most changes to the file need no new revision: an added field
/// an older peer may ignore is simply added. The number grows only with a change the other side must know about before it is
/// relied on; <c>ReleaseFactsTests.ContractsArePinned</c> pins it, so such a change has to say so.
/// </summary>
public static class AiContractRevision
{
    /// <summary>The revision of this build. Revision 1 is the link as it stands at the first public release.</summary>
    public const int Current = 1;
}
