// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using CouchSubs.Core.LgTv;
using Xunit;
using Tv = CouchSubs.Core.LgTv.LgTv;

namespace CouchSubs.Core.Tests;

/// <summary>
/// sdb açamayınca 8002 uzaktan kumanda bağlantısına geçilsin mi (#1862). Ortak deneme dosyası samsung-remote-rule.json
/// (Mac/iPhone <c>SamsungRemoteRuleTests</c>, Android <c>SamsungRemoteRuleTest</c> aynı dosyayı okur). Açma yolu testleri
/// Mac/iPhone'dakilerle aynı; her test kendi adresini kullanır (<see cref="SamsungAppKnowledge"/> ortaktır).
/// </summary>
public class SamsungRemoteRuleTests
{
    private static JsonDocument Fixture() => JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("samsung-remote-rule.json")));

    private static SamsungSdbOpen Sdb(JsonElement item) => Enum.Parse<SamsungSdbOpen>(item.GetProperty("sdb").GetString()!, ignoreCase: true);

    [Fact]
    public void Steps()
    {
        using var fixture = Fixture();
        var items = fixture.RootElement.GetProperty("steps").EnumerateArray().ToList();
        Assert.True(items.Count > 5);
        foreach (var item in items)
        {
            var step = SamsungRemoteRule.Step(item.GetProperty("connected").GetBoolean(), item.GetProperty("asked").GetBoolean(), Sdb(item),
                item.GetProperty("sdbKnown").GetBoolean(), item.TryGetProperty("waits", out var waits) ? waits.GetInt32() : 0);
            Assert.True(step == Enum.Parse<SamsungRemoteStep>(item.GetProperty("step").GetString()!, ignoreCase: true), item.GetProperty("name").GetString());
        }
    }

    [Fact]
    public void Asks()
    {
        using var fixture = Fixture();
        foreach (var item in fixture.RootElement.GetProperty("asks").EnumerateArray())
        {
            var ask = new SamsungOpenAsk();
            foreach (var step in item.GetProperty("events").EnumerateArray())
            {
                switch (step.GetString())
                {
                    case "connected": ask.Connected(); break;
                    case "request": ask.Request(); break;
                    case "waited": ask.Waited(); break;
                    default: Assert.Fail(step.GetString()); break;
                }
            }
            var name = item.GetProperty("name").GetString();
            Assert.True(ask.Asked == item.GetProperty("asked").GetBoolean(), name);
            Assert.True(ask.Waits == item.GetProperty("waits").GetInt32(), name);
        }
    }

    [Fact]
    public void Lines()
    {
        using var fixture = Fixture();
        foreach (var item in fixture.RootElement.GetProperty("lines").EnumerateArray())
        {
            var host = item.GetProperty("host").GetString()!;
            var line = item.GetProperty("kind").GetString() switch
            {
                "remote" => SamsungRemoteRule.RemoteLine(host, Sdb(item), item.GetProperty("permission").GetBoolean()),
                "wait" => SamsungRemoteRule.WaitLine(host),
                "connected" => SamsungRemoteRule.ConnectedLine(host),
                "notSent" => SamsungRemoteRule.NotSentLine(host),
                "sent" => SamsungRemoteRule.SentLine(host),
                "noConnection" => SamsungRemoteRule.NoConnectionLine(host),
                var kind => throw new InvalidOperationException(kind),
            };
            Assert.Equal(item.GetProperty("text").GetString(), line);
        }
    }

    private sealed class Remote : ITvControl
    {
        public int Launches { get; private set; }
        public int Disposes { get; private set; }
        public Exception? Error { get; set; }
        public Task LaunchAsync(string appId, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken = default)
        {
            if (Error is not null) throw Error;
            Launches++;
            return Task.CompletedTask;
        }
        public Task<string> ForegroundAppIdAsync(CancellationToken cancellationToken = default) => Task.FromResult("");
        public void Dispose() => Disposes++;
    }

    /// <summary>Açma yolunun sahte TV'si: sdb sonuçları sırayla verilir, 8002 bağlantıları sayılır.</summary>
    private sealed class Path(string host)
    {
        public string Host { get; } = host;
        public string Current { get; private set; } = host;
        public Remote Remote { get; } = new();
        public SamsungOpenAsk Ask { get; } = new();
        public Queue<SamsungSdbOpen> Sdb { get; } = new();
        public List<string> SdbHosts { get; } = [];
        public int RemoteConnects { get; private set; }
        public int Searches { get; private set; }
        public string? MovesTo { get; init; }
        public bool Connected { get; set; }
        public bool ConnectsWhileAsking { get; init; }
        public Exception? RemoteError { get; init; }
        public List<string> Lines { get; } = [];

        public Task LaunchAsync() => new SamsungLauncher(_ =>
            {
                SdbHosts.Add(Current);
                return Task.FromResult(Sdb.TryDequeue(out var next) ? next : SamsungSdbOpen.Unreachable);
            }, () => Connected, () =>
            {
                RemoteConnects++;
                if (RemoteError is not null) throw RemoteError;
                if (ConnectsWhileAsking) Connected = true;
                return Task.FromResult<ITvControl>(Remote);
            }, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(5), Lines.Add, () => Current, Ask, () => true, () =>
            {
                Searches++;
                if (MovesTo is null) return Task.FromResult(false);
                SamsungAppKnowledge.Carry(Current, MovesTo);
                Current = MovesTo;
                return Task.FromResult(true);
            }).LaunchAsync("x", new Dictionary<string, string>());
    }

    /// <summary>sdb denenirken uygulama kendisi bağlandı: 8002 hiç açılmaz, deneme başarılıdır.</summary>
    [Fact]
    public async Task ConnectedAppNeverGetsARemoteConnection()
    {
        var path = new Path("10.18.62.1") { Connected = true };
        await path.LaunchAsync();
        Assert.Equal(0, path.RemoteConnects);
        Assert.Equal([SamsungRemoteRule.ConnectedLine(path.Host)], path.Lines);
    }

    /// <summary>TV izin sorarken uygulama kendisi bağlandı: açma komutu gitmez, bağlantı kapanır, sdb bilgisi kalır.</summary>
    [Fact]
    public async Task AppThatConnectsDuringThePermissionPromptGetsNoCommand()
    {
        var path = new Path("10.18.62.2") { ConnectsWhileAsking = true };
        SamsungAppKnowledge.MarkSdb(path.Host, notify: false);
        await path.LaunchAsync();
        Assert.Equal(1, path.RemoteConnects);
        Assert.Equal(0, path.Remote.Launches);
        Assert.Equal(1, path.Remote.Disposes);
        Assert.Equal(SamsungRemoteRule.NotSentLine(path.Host), path.Lines[^1]);
        Assert.True(SamsungAppKnowledge.OpensWithSdb(path.Host));
    }

    /// <summary>Liste beklenirken bağlandı (<see cref="SamsungClient.AppConnected"/>): hata sayılmaz, "gönderildi" yazılmaz.</summary>
    [Fact]
    public async Task AppThatConnectsWhileTheListIsReadGetsNoCommand()
    {
        var path = new Path("10.18.62.3");
        path.Remote.Error = new SsapException(SamsungClient.AlreadyConnectedReason);
        await path.LaunchAsync();
        Assert.Equal(SamsungRemoteRule.NotSentLine(path.Host), path.Lines[^1]);
    }

    /// <summary>
    /// sdb ile açılan TV'de kısa kesinti: arka plan iki deneme 8002'ye geçmeden bekler, sonra geçer; ulaşılınca sdb bilgisi silinir.
    /// </summary>
    [Fact]
    public async Task BackgroundWaitsOnATvThatOpensWithSdb()
    {
        var path = new Path("10.18.62.4");
        path.Sdb.Enqueue(SamsungSdbOpen.Launched);
        await path.LaunchAsync();
        Assert.True(SamsungAppKnowledge.OpensWithSdb(path.Host));
        path.Ask.Connected();

        await Assert.ThrowsAsync<SamsungOpenWaitingException>(path.LaunchAsync);
        await Assert.ThrowsAsync<SamsungOpenWaitingException>(path.LaunchAsync);
        Assert.Equal(0, path.RemoteConnects);
        Assert.Equal(2, path.Searches);
        Assert.Contains(SamsungRemoteRule.WaitLine(path.Host), path.Lines);

        await path.LaunchAsync();
        Assert.Equal(1, path.RemoteConnects);
        Assert.Equal(1, path.Remote.Launches);
        Assert.False(SamsungAppKnowledge.OpensWithSdb(path.Host));
        Assert.Equal(SamsungRemoteRule.SentLine(path.Host), path.Lines[^1]);
    }

    /// <summary>
    /// Kullanıcı istedi ya da çeviri başlıyor: sdb'ye ulaşılamayınca 8002. 8002'ye de ulaşılamadıysa TV ağda değildir, sdb
    /// bilgisi kalır.
    /// </summary>
    [Fact]
    public async Task AskedOpenUsesTheRemoteAtOnce()
    {
        var path = new Path("10.18.62.5") { RemoteError = new IOException() };
        SamsungAppKnowledge.MarkSdb(path.Host, notify: false);
        await Assert.ThrowsAsync<IOException>(path.LaunchAsync);
        Assert.Equal(1, path.RemoteConnects);
        Assert.Equal([SamsungRemoteRule.RemoteLine(path.Host, SamsungSdbOpen.Unreachable, true), SamsungRemoteRule.NoConnectionLine(path.Host)], path.Lines);
        Assert.True(SamsungAppKnowledge.OpensWithSdb(path.Host));
    }

    /// <summary>sdb'nin hiç çalışmadığı TV'de ve TV sdb'de yanıt verip açmadığında arka plan 8002'yi eskisi gibi kullanır.</summary>
    [Fact]
    public async Task BackgroundUsesTheRemoteWhenSdbNeverWorkedOrAnswered()
    {
        var never = new Path("10.18.62.6");
        never.Ask.Connected();
        await never.LaunchAsync();
        Assert.Equal(1, never.Remote.Launches);

        var answered = new Path("10.18.62.7");
        SamsungAppKnowledge.MarkSdb(answered.Host, notify: false);
        answered.Ask.Connected();
        answered.Sdb.Enqueue(SamsungSdbOpen.Failed);
        await answered.LaunchAsync();
        Assert.Equal(1, answered.Remote.Launches);
        Assert.True(SamsungAppKnowledge.OpensWithSdb(answered.Host));
    }

    /// <summary>Beklemeden önce TV ağda aranır (8002 açılmadan): yeni adreste sdb ile açılır (Samsung 55QN70F, #1540).</summary>
    [Fact]
    public async Task MovedTvIsFoundWithoutTheRemote()
    {
        var path = new Path("10.18.62.8") { MovesTo = "10.18.62.9" };
        SamsungAppKnowledge.MarkSdb(path.Host, notify: false);
        path.Ask.Connected();
        path.Sdb.Enqueue(SamsungSdbOpen.Unreachable);
        path.Sdb.Enqueue(SamsungSdbOpen.Launched);
        await path.LaunchAsync();
        Assert.Equal([path.Host, "10.18.62.9"], path.SdbHosts);
        Assert.Equal(0, path.RemoteConnects);
        Assert.True(SamsungAppKnowledge.OpensWithSdb("10.18.62.9"));
    }

    /// <summary>
    /// Bekçi: bekleyen deneme "TV'ye ulaşılamadı" diye bildirilir; uygulama bağlanınca istek biter, OpenNow yeniden ister.
    /// </summary>
    [Fact]
    public async Task KeeperSharesTheAskWithTheLauncher()
    {
        var ask = new SamsungOpenAsk();
        var connected = true;
        List<TvOpenProblem?> results = [];
        using var keeper = new TvKeeper(() => Task.FromResult<ITvControl>(new Remote { Error = new SamsungOpenWaitingException() }), "x",
            new Dictionary<string, string>(), () => connected, onOpenResult: results.Add, ask: ask);
        Assert.True(ask.Asked);
        await keeper.TickAsync();
        Assert.False(ask.Asked);
        connected = false;
        await keeper.TickAsync();
        Assert.Equal([TvOpenProblem.Unreachable], results);
        keeper.Reconnect();
        Assert.False(ask.Asked);
        keeper.OpenNow();
        Assert.True(ask.Asked);
    }

    /// <summary>Bağlanmadan arama yalnız kimliği aynı TV'yi alır ve bağlanma denemesiyle aynı aralığa uyar.</summary>
    [Fact]
    public async Task LocatorRelocatesOnlyByIdentity()
    {
        const string id = "uuid:0a1b2c3d-1111-2222-3333-444455556666";
        var searches = 0;
        List<string> moves = [];
        var locator = new TvLocator(new Tv("Salon", "192.168.1.50", TvBrand.Samsung, Uuid: id), _ => throw new IOException(), () =>
        {
            searches++;
            return Task.FromResult<IReadOnlyList<Tv>>([new Tv("Salon", "192.168.1.77", TvBrand.Samsung, Uuid: id)]);
        }, tv => moves.Add(tv.Host));
        Assert.True(await locator.RelocateAsync());
        Assert.False(await locator.RelocateAsync());
        Assert.Equal(1, searches);
        Assert.Equal(["192.168.1.77"], moves);
        Assert.Equal("192.168.1.77", locator.Current.Host);

        var nameless = new TvLocator(new Tv("Salon", "192.168.1.50", TvBrand.Samsung), _ => throw new IOException(),
            () => Task.FromResult<IReadOnlyList<Tv>>([new Tv("Salon", "192.168.1.77", TvBrand.Samsung)]), _ => { });
        Assert.False(await nameless.RelocateAsync());
    }
}
