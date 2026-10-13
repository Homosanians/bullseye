using System.Globalization;
using Bullseye.Control.Onvif;

namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// One camera of a run. Everything the tool prints names it by <see cref="Name"/>; the
/// host stays in <see cref="Device"/> and is printed only in the mapping.
/// </summary>
public sealed record RosterCamera(int Index, DiscoveredDevice Device)
{
    /// <summary>What progress lines and tables call the camera: <c>camera 3</c>.</summary>
    public string Name => string.Create(CultureInfo.InvariantCulture, $"camera {Index}");

    /// <summary>The value of the <c>Camera</c> logging scope: the index alone.</summary>
    public string ScopeValue => Index.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The cameras of one run, numbered from 1 in the order they were named or found.
/// An index is a position in this run only: discovery sorts by host, so a camera that
/// joins or stops answering moves the indices after it.
/// </summary>
public sealed class CameraRoster
{
    public CameraRoster(IEnumerable<DiscoveredDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        Cameras = [.. devices.Select((device, position) => new RosterCamera(position + 1, device))];
    }

    public IReadOnlyList<RosterCamera> Cameras { get; }

    /// <summary>One line per camera that ties its index to its host. The only text that holds a host.</summary>
    public IReadOnlyList<string> MappingLines() =>
        [.. Cameras.Select(camera => $"{camera.Name} = {camera.Device.DeviceService.Authority}")];

    /// <summary>
    /// Finds the camera a <c>--debug-camera</c> value means: its index, its host, its host
    /// and port, or its service address. Null when the value names no camera of this run.
    /// </summary>
    public RosterCamera? Resolve(string selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        string text = selector.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
        {
            return index >= 1 && index <= Cameras.Count ? Cameras[index - 1] : null;
        }

        if (text.Contains("://", StringComparison.Ordinal))
        {
            return Uri.TryCreate(text, UriKind.Absolute, out Uri? address)
                ? Cameras.FirstOrDefault(camera => Uri.Compare(
                    camera.Device.DeviceService,
                    address,
                    UriComponents.HostAndPort,
                    UriFormat.Unescaped,
                    StringComparison.OrdinalIgnoreCase) == 0)
                : null;
        }

        return Cameras.FirstOrDefault(camera => string.Equals(camera.Device.DeviceService.Authority, text, StringComparison.OrdinalIgnoreCase))
            ?? Cameras.FirstOrDefault(camera => string.Equals(camera.Device.DeviceService.Host, text, StringComparison.OrdinalIgnoreCase));
    }
}
