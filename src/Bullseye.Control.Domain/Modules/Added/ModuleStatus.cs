namespace Bullseye.Control.Domain.Modules.Added;

/// <summary>What a person is told of an added module. Each has a next step, so that no module is stuck.</summary>
public enum ModuleStatus
{
    /// <summary>Its program has not said what it is yet.</summary>
    Waiting,

    /// <summary>What its program sent has mistakes; the program is told which.</summary>
    Broken,

    /// <summary>It waits to be allowed, for the first time or again, and does nothing until then.</summary>
    Asking,

    /// <summary>Its program is connected.</summary>
    Connected,

    /// <summary>It works as before and asks for more.</summary>
    AskingMore,

    /// <summary>Its program is not connected. It may come back by itself.</summary>
    NotConnected,

    /// <summary>It sends more than it may.</summary>
    OverLimit,

    /// <summary>Its key has ended, or its maker is disabled.</summary>
    NeedsKey,

    /// <summary>A person switched it off.</summary>
    Off,

    /// <summary>No module that is not part of Bullseye does anything now.</summary>
    DeveloperModeOff,
}

/// <summary>Which status a module has, and its name for programs.</summary>
public static class ModuleStatuses
{
    /// <summary>
    /// What is first of all that is so of the module: what keeps it from doing anything, then what is wrong, then what is asked, and
    /// last whether its program is connected. That it sends too much or needs another key is not in the record.
    /// </summary>
    /// <param name="hasMistakes">Whether the last manifest its program sent had mistakes, or was another module's.</param>
    /// <param name="isConnected">Whether its channel is open.</param>
    public static ModuleStatus Of(AddedModule module, bool developerMode, bool hasMistakes, bool isConnected)
    {
        ArgumentNullException.ThrowIfNull(module);
        return !developerMode ? ModuleStatus.DeveloperModeOff
            : module is { Allowed: true, On: false } ? ModuleStatus.Off
            : hasMistakes ? ModuleStatus.Broken
            : module is { Allowed: false, Asked: null } ? ModuleStatus.Waiting
            : !module.Allowed ? ModuleStatus.Asking
            : module.Asked is not null && module.RefusedRevision != module.Revision ? ModuleStatus.AskingMore
            : isConnected ? ModuleStatus.Connected
            : ModuleStatus.NotConnected;
    }

    public static string NameOf(ModuleStatus status) => status switch
    {
        ModuleStatus.Waiting => "waiting",
        ModuleStatus.Broken => "broken",
        ModuleStatus.Asking => "asking",
        ModuleStatus.Connected => "connected",
        ModuleStatus.AskingMore => "asking_more",
        ModuleStatus.NotConnected => "not_connected",
        ModuleStatus.OverLimit => "over_limit",
        ModuleStatus.NeedsKey => "needs_key",
        ModuleStatus.Off => "off",
        ModuleStatus.DeveloperModeOff => "developer_mode_off",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };
}
