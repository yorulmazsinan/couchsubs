// SPDX-License-Identifier: AGPL-3.0-only

using Xunit;

namespace CouchSubs.Core.Tests;

public sealed class WifiLinkTests
{
    [Fact]
    public void Line()
    {
        Assert.Equal("Wi-Fi: 2,4 GHz (kanal 1), sinyal -43 dBm, 144 Mbps", WifiLink.Line("2,4", 1, "-43 dBm", 144));
        Assert.Equal("Wi-Fi: 5 GHz", WifiLink.Line("5", null, null, 0));
    }

    [Theory]
    [InlineData("    SSID                   : Ev\r\n    Radio type             : 802.11n\r\n    Channel                : 1\r\n    Receive rate (Mbps)    : 144.4\r\n    Transmit rate (Mbps)   : 130\r\n    Signal                 : 87% \r\n",
        "Wi-Fi: 2,4 GHz (kanal 1), sinyal %87, 144 Mbps")]
    [InlineData("    SSID                   : Ev\n    Radyo türü             : 802.11ac\n    Kanal                  : 36\n    Alma hızı (Mbps)       : 866,7\n    Sinyal                 : %92\n",
        "Wi-Fi: 5 GHz (kanal 36), sinyal %92, 866 Mbps")]
    [InlineData("    Band                   : 6 GHz\n    Channel                : 5\n    Signal                 : 100%\n", "Wi-Fi: 6 GHz (kanal 5), sinyal %100")]
    [InlineData("    State                  : disconnected\n", null)]
    [InlineData("", null)]
    public void ReadsNetshOutput(string output, string? expected)
    {
        Assert.Equal(expected, WifiLink.Parse(output));
        if (expected is not null) Assert.DoesNotContain("Ev", expected);
    }
}
