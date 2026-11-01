using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>Network figures from proc net dev text.</summary>
public class NetworkReaderTests
{
    private const string NetDev =
        "Inter-|   Receive                                                |  Transmit\n"
        + " face |bytes    packets errs drop fifo frame compressed multicast|bytes    packets errs drop fifo colls carrier compressed\n"
        + "    lo: 9000 90 0 0 0 0 0 0 9000 90 0 0 0 0 0 0\n"
        + "  eth0: 1000 10 1 2 0 0 0 0 2000 20 3 4 0 0 0 0\n"
        + "eth1:500 5 0 1 0 0 0 0 700 7 1 0 0 0 0 0\n";

    [Fact]
    public void Every_interface_but_loopback_is_summed()
    {
        Assert.Equal(new NetworkCounters(1500, 15, 2700, 27, 5, 7), NetworkReader.Parse(NetDev));
    }

    [Fact]
    public void Missing_or_malformed_text_gives_no_counters()
    {
        Assert.Null(NetworkReader.Parse(null));
        Assert.Null(NetworkReader.Parse(""));
        Assert.Null(NetworkReader.Parse("  eth0: 1 2 x\n"));
        Assert.Null(NetworkReader.Parse("    lo: 9000 90 0 0 0 0 0 0 9000 90 0 0 0 0 0 0\n"));
    }

    [Fact]
    public void Rates_are_bits_and_packets_a_second()
    {
        var before = new NetworkCounters(1_000_000, 1000, 5_000_000, 2000, 1, 2);
        var after = new NetworkCounters(19_500_000, 1600, 5_500_000, 2400, 4, 9);

        NetworkRates rates = NetworkReader.Rate(before, after, TimeSpan.FromSeconds(2))!.Value;

        Assert.Equal(74_000_000, rates.InBitsPerSecond);
        Assert.Equal(2_000_000, rates.OutBitsPerSecond);
        Assert.Equal(500, rates.PacketsPerSecond);
        Assert.Equal(3, rates.ErrorsAdded);
        Assert.Equal(7, rates.DropsAdded);
    }

    [Fact]
    public void A_link_speed_of_minus_one_is_unknown()
    {
        Assert.Null(NetworkReader.ParseLinkBitsPerSecond("-1\n"));
        Assert.Null(NetworkReader.ParseLinkBitsPerSecond(null));
        Assert.Null(NetworkReader.ParseLinkBitsPerSecond("fast"));
        Assert.Equal(1_000_000_000, NetworkReader.ParseLinkBitsPerSecond("1000\n"));
    }

    [Fact]
    public void A_counter_that_went_back_gives_no_rate()
    {
        var before = new NetworkCounters(1000, 10, 2000, 20, 1, 1);

        Assert.Null(NetworkReader.Rate(before, before with { SentBytes = 1999 }, TimeSpan.FromSeconds(2)));
        Assert.Null(NetworkReader.Rate(before, before with { Drops = 0 }, TimeSpan.FromSeconds(2)));
        Assert.Null(NetworkReader.Rate(before, before, TimeSpan.Zero));
    }

    [Fact]
    public void Only_the_interfaces_it_is_told_to_count_are_summed()
    {
        const string text =
            "    lo: 9000 90 0 0 0 0 0 0 9000 90 0 0 0 0 0 0\n"
            + "  eth0: 1000 10 1 2 0 0 0 0 2000 20 3 4 0 0 0 0\n"
            + "docker0: 5000 50 0 0 0 0 0 0 6000 60 0 0 0 0 0 0\n"
            + "veth1a2b: 6000 60 0 0 0 0 0 0 5000 50 0 0 0 0 0 0\n";

        Assert.Equal(new NetworkCounters(1000, 10, 2000, 20, 4, 6), NetworkReader.Parse(text, name => name == "eth0"));
    }
}
