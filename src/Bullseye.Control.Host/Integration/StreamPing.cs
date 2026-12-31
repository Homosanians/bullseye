namespace Bullseye.Control.Host.Integration;

/// <summary>
/// How a program's socket is asked whether the line still stands. It is there to find dead lines only: one that dies without a word would
/// otherwise hold its place among the token's streams for as long as TCP hopes.
/// </summary>
/// <param name="Timeout">
/// How long the answer may take. It is long, because a ping waits its turn behind every message on the way, and many programs answer it only
/// when they have read that far: one that works on each event and reads on may well take half a minute. A program that has stopped reading is
/// found sooner by <see cref="IntegrationStream.SendWithin"/>.
/// </param>
public sealed record StreamPing(TimeSpan Interval, TimeSpan Timeout)
{
    public static readonly StreamPing Default = new(TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(2));

    public WebSocketAcceptContext ToAcceptContext() => new() { KeepAliveInterval = Interval, KeepAliveTimeout = Timeout };
}
