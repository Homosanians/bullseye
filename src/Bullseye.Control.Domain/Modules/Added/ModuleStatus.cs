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
    public static ModuleStatus Of(AddedModule module, bool developerMode, bool hasMistakes) => ModuleStatus.Waiting;

    public static string NameOf(ModuleStatus status) => string.Empty;
}
