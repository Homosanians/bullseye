using System.Net;
using System.Net.Sockets;
using Bullseye.Control.Host.Notifications;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class PushConnectTests
{
    [Fact]
    public async Task Each_family_is_looked_up_on_its_own_and_IPv4_comes_first()
    {
        var asked = new List<AddressFamily>();
        PushConnect.Lookup lookup = (_, family, _) =>
        {
            lock (asked)
            {
                asked.Add(family);
            }

            return Task.FromResult<IPAddress[]>(family == AddressFamily.InterNetwork ? [IPAddress.Parse("192.0.2.10")] : [IPAddress.Parse("2001:db8::10")]);
        };

        IReadOnlyList<IPAddress> addresses = await PushConnect.AddressesAsync("push.example", lookup, CancellationToken.None);

        Assert.DoesNotContain(AddressFamily.Unspecified, asked);
        Assert.Contains(AddressFamily.InterNetwork, asked);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), addresses[0]);
        if (Socket.OSSupportsIPv6)
        {
            Assert.Equal(IPAddress.Parse("2001:db8::10"), addresses[1]);
        }
    }

    [Fact]
    public async Task An_address_literal_is_not_looked_up()
    {
        PushConnect.Lookup lookup = (_, _, _) => throw new InvalidOperationException("no lookup expected");

        IReadOnlyList<IPAddress> addresses = await PushConnect.AddressesAsync("127.0.0.1", lookup, CancellationToken.None);

        Assert.Equal([IPAddress.Loopback], addresses);
    }

    [Fact]
    public async Task An_address_that_refuses_is_passed_over_for_the_next()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        // A closed port on 127.0.0.2 refuses at once, as a family with no route does; the listener is next.
        PushConnect.Lookup lookup = (_, family, _) =>
            Task.FromResult<IPAddress[]>(family == AddressFamily.InterNetwork ? [IPAddress.Parse("127.0.0.2"), IPAddress.Loopback] : []);
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> callback = PushConnect.Callback(lookup);

        // SocketsHttpConnectionContext has no public constructor, so the handler drives the callback.
        using var handler = new SocketsHttpHandler { ConnectCallback = callback, ConnectTimeout = TimeSpan.FromSeconds(5) };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        Task accepted = listener.AcceptTcpClientAsync();
        Task<HttpResponseMessage> send = client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"http://push.example:{port}/"));

        Assert.Same(accepted, await Task.WhenAny(accepted, Task.Delay(TimeSpan.FromSeconds(10))));
        listener.Stop();
        await Assert.ThrowsAnyAsync<Exception>(() => send);
    }

    [Fact]
    public async Task A_name_with_no_address_of_either_family_fails_as_not_found()
    {
        PushConnect.Lookup lookup = (_, _, _) => Task.FromResult<IPAddress[]>([]);
        using var handler = new SocketsHttpHandler { ConnectCallback = PushConnect.Callback(lookup) };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri("http://push.example/")));

        SocketException socket = Assert.IsType<SocketException>(error.InnerException);
        Assert.Equal(SocketError.HostNotFound, socket.SocketErrorCode);
    }
}
