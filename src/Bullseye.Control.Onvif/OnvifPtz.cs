namespace Bullseye.Control.Onvif;

/// <summary>A camera's PTZ over its ONVIF PTZ service, through one profile. Made by <see cref="OnvifClient.OpenPtzAsync"/>.</summary>
public sealed class OnvifPtz : IPtz
{
    private readonly OnvifClient _client;
    private readonly Uri _service;
    private readonly string _profile;

    internal OnvifPtz(OnvifClient client, Uri service, string profile, PtzNode node)
    {
        _client = client;
        _service = service;
        _profile = profile;
        Node = node;
    }

    public PtzNode Node { get; }

    /// <summary>The profile token the PTZ is driven through.</summary>
    public string ProfileToken => _profile;

    /// <summary>The address of the PTZ service it is driven through.</summary>
    public Uri Service => _service;

    public Task ContinuousMoveAsync(double pan, double tilt, double zoom, TimeSpan timeout, CancellationToken cancellationToken) =>
        _client.CallAsync(_service, PtzMessages.ContinuousMoveFor(_profile, Node, pan, tilt, zoom, timeout), cancellationToken);

    public Task StopAsync(bool panTilt, bool zoom, CancellationToken cancellationToken) =>
        _client.CallAsync(_service, PtzMessages.Stop(_profile, panTilt, zoom), cancellationToken);

    public Task RelativeMoveAsync(PtzRelativeMove move, CancellationToken cancellationToken) =>
        _client.CallAsync(_service, PtzMessages.RelativeMoveFor(_profile, Node, move), cancellationToken);

    public Task AbsoluteMoveAsync(PtzPosition position, CancellationToken cancellationToken) =>
        _client.CallAsync(_service, PtzMessages.AbsoluteMoveFor(_profile, Node, position), cancellationToken);

    public async Task<PtzStatus> GetStatusAsync(CancellationToken cancellationToken) =>
        PtzMessages.ParseStatus(await _client.CallAsync(_service, PtzMessages.GetStatus(_profile), cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<PtzPreset>> GetPresetsAsync(CancellationToken cancellationToken) =>
        PtzMessages.ParsePresets(await _client.CallAsync(_service, PtzMessages.GetPresets(_profile), cancellationToken).ConfigureAwait(false));

    public Task GotoPresetAsync(string token, CancellationToken cancellationToken) =>
        _client.CallAsync(_service, PtzMessages.GotoPreset(_profile, token), cancellationToken);

    public async Task<string?> SetPresetAsync(string? name, string? token, CancellationToken cancellationToken) =>
        PtzMessages.ParseSetPresetToken(await _client.CallAsync(_service, PtzMessages.SetPreset(_profile, name, token), cancellationToken).ConfigureAwait(false));

    public Task RemovePresetAsync(string token, CancellationToken cancellationToken) =>
        _client.CallAsync(_service, PtzMessages.RemovePreset(_profile, token), cancellationToken);

    public Task GotoHomeAsync(CancellationToken cancellationToken) =>
        _client.CallAsync(_service, PtzMessages.GotoHomePosition(_profile), cancellationToken);

    public Task SetHomeAsync(CancellationToken cancellationToken) =>
        _client.CallAsync(_service, PtzMessages.SetHomePosition(_profile), cancellationToken);

    /// <summary>Nothing is held open: the client and its connection belong to whoever made them.</summary>
    public void Dispose()
    {
    }
}
