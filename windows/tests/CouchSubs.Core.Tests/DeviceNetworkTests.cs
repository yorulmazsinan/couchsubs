// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using CouchSubs.Core.LgTv;
using Xunit;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Konsol bağlantısının bu bilgisayarın kendi ağı yüzünden kopması (CS-FP6D4M). Ortak deneme dosyası device-network.json
/// (Mac/iPhone <c>DeviceNetworkTests</c>, Android <c>DeviceNetworkTest</c> aynı dosyayı okur); Xbox'ın yeniden deneme hakkı
/// Shell testlerindeki <c>XboxDeviceNetworkTests</c>'te.
/// </summary>
public sealed class DeviceNetworkTests
{
    private static readonly JsonElement Fixture = JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("device-network.json"))).RootElement;

    private static IEnumerable<(string Name, IEnumerable<(string Label, JsonElement Step)> Steps)> Cases(string group)
    {
        var cases = Fixture.GetProperty(group).EnumerateArray().ToList();
        Assert.NotEmpty(cases);
        return cases.Select(item => (item.GetProperty("name").GetString()!,
            item.GetProperty("steps").EnumerateArray().Select((step, index) => ($"{item.GetProperty("name").GetString()} #{index}", step))));
    }

    private static long? Number(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetInt64();

    [Fact]
    public void StateCases()
    {
        foreach (var (_, steps) in Cases("state"))
        {
            var state = new DeviceNetworkState();
            foreach (var (label, step) in steps)
            {
                var now = step.GetProperty("at").GetInt64();
                if (step.TryGetProperty("online", out var online)) { state.Update(online.GetBoolean(), now); continue; }
                var expected = step.GetProperty("expect");
                if (step.TryGetProperty("cause", out var cause))
                {
                    var found = state.Cause(Number(cause.GetProperty("lastFrame")), cause.GetProperty("attempt").GetInt64());
                    (long, bool)? actual = found is { } last ? (last.Seconds(now), last.ReturnedMs is null) : null;
                    (long, bool)? wanted = expected.ValueKind == JsonValueKind.Null ? null
                        : (expected.GetProperty("seconds").GetInt64(), expected.GetProperty("offline").GetBoolean());
                    Assert.True(wanted == actual, $"{label}: {actual}");
                    continue;
                }
                var retry = state.NextRetryStep(step.GetProperty("retrySince").GetInt64(), now);
                DeviceNetworkState.RetryStep expectedStep = expected.ValueKind == JsonValueKind.Number
                    ? new(DeviceNetworkState.RetryStepKind.Wait, expected.GetInt64())
                    : new(expected.GetString() == "ready" ? DeviceNetworkState.RetryStepKind.Ready : DeviceNetworkState.RetryStepKind.GiveUp);
                Assert.True(expectedStep == retry, $"{label}: {retry}");
            }
        }
    }

    [Fact]
    public void ConsoleCases()
    {
        foreach (var (_, steps) in Cases("console"))
        {
            long now = 0;
            var online = false;
            var network = new DeviceNetwork(() => now);
            network.Attach(this, () => online ? ["192.168.1.40"] : []);
            var drop = new DeviceNetworkDrop(network);
            foreach (var (label, step) in steps)
            {
                now = step.GetProperty("at").GetInt64();
                if (step.TryGetProperty("online", out var value))
                {
                    online = value.GetBoolean();
                    network.Refresh();
                    continue;
                }
                var line = drop.Note(step.GetProperty("event").GetString() switch
                {
                    "connecting" => DeviceNetworkDrop.Event.Connecting,
                    "streaming" => DeviceNetworkDrop.Event.Streaming,
                    "networkDrop" => DeviceNetworkDrop.Event.NetworkDrop,
                    _ => DeviceNetworkDrop.Event.OtherDisconnect,
                });
                Assert.True(step.GetProperty("active").GetBoolean() == drop.Active, label);
                Assert.True((step.TryGetProperty("log", out var log) && log.GetBoolean()) == line is not null, label);
            }
        }
    }

    [Fact]
    public void LogLines()
    {
        var lines = Fixture.GetProperty("lines");
        foreach (var line in lines.GetProperty("drop").EnumerateArray())
            Assert.Equal(line.GetProperty("expect").GetString(), DeviceNetworkState.DropLine(line.GetProperty("seconds").GetInt64(),
                line.GetProperty("offline").GetBoolean(), line.GetProperty("attempt").GetInt32()));
        var console = lines.GetProperty("console");
        Assert.Equal(console.GetProperty("expect").GetString(),
            DeviceNetworkState.ConsoleLine(console.GetProperty("seconds").GetInt64(), console.GetProperty("offline").GetBoolean()));
        var returned = lines.GetProperty("returned");
        Assert.Equal(returned.GetProperty("expect").GetString(), DeviceNetworkState.ReturnedLine(returned.GetProperty("seconds").GetInt64()));
        Assert.Equal(lines.GetProperty("limit").GetString(), DeviceNetworkState.LimitLine);
        Assert.Equal(lines.GetProperty("waitLimit").GetString(), DeviceNetworkState.WaitLimitLine);
    }

    /// Ayrı bir ağ dinleyicisi yoktur: adres izleyicisi besler. Kendi kendine verilen 169.254 adresi ağ sayılmaz.
    [Fact]
    public void TheAddressWatcherFeedsTheNetworkState()
    {
        long now = 1000;
        IReadOnlyList<string> addresses = ["192.168.1.40"];
        var network = new DeviceNetwork(() => now);
        using var watcher = new SenderAddressWatcher((_, _) => { }, () => addresses, network: network);
        addresses = [];
        Assert.Null(network.Cause(null, 0));
        addresses = ["192.168.1.40"];
        watcher.Start();
        addresses = ["169.254.10.20"];
        now = 5000;
        Assert.Equal(new(DeviceNetworkState.RetryStepKind.Wait, DeviceNetworkState.PollMs), network.NextRetryStep(5000));
        Assert.True(network.IsOffline);
        addresses = ["192.168.1.41"];
        now = 17_000;
        Assert.Equal(new DeviceNetwork.DropCause(12, false), network.Cause(4000, 1000));
        Assert.Equal(12, network.LastOutageSeconds);
    }

    /// İzleyici durunca ağ hep var sayılır; yenisi başladıysa eskisinin durması onu etkilemez.
    [Fact]
    public void AStoppedWatcherNoLongerFeeds()
    {
        long now = 1000;
        IReadOnlyList<string> addresses = ["192.168.1.40"];
        var network = new DeviceNetwork(() => now);
        var old = new SenderAddressWatcher((_, _) => { }, () => ["10.0.0.2"], network: network);
        var current = new SenderAddressWatcher((_, _) => { }, () => addresses, network: network);
        old.Start();
        current.Start();
        old.Dispose();
        addresses = [];
        now = 5000;
        Assert.Equal(new DeviceNetwork.DropCause(0, true), network.Cause(4000, 1000));
        current.Dispose();
        Assert.Null(network.Cause(4000, 1000));
        Assert.Equal(new(DeviceNetworkState.RetryStepKind.Ready), network.NextRetryStep(5000));
    }

    /// Wi-Fi gidince sanal bağdaştırıcının (Hyper-V, VirtualBox) adresi durur; o ev ağı sayılmaz.
    [Fact]
    public void VirtualAdaptersAreNotTheHomeNetwork()
    {
        static LocalNetwork.AdapterAddress Adapter(string name, string description, string address) =>
            new(name, description, NetworkInterfaceType.Ethernet, IPAddress.Parse(address), IPAddress.Parse("255.255.255.0"), false);
        LocalNetwork.AdapterAddress[] adapters =
        [
            Adapter("vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", "172.20.1.1"),
            Adapter("Ethernet 3", "VirtualBox Host-Only Ethernet Adapter", "192.168.56.1"),
            Adapter("Wi-Fi", "Intel(R) Wi-Fi 6 AX201", "169.254.10.20"),
        ];
        Assert.Empty(LocalNetwork.HomeAddresses(adapters));
        Assert.Equal(["192.168.1.40"], LocalNetwork.HomeAddresses([.. adapters, Adapter("Wi-Fi", "Intel(R) Wi-Fi 6 AX201", "192.168.1.40")]));
    }
}
