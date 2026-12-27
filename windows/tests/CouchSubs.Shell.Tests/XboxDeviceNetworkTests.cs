// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.CompilerServices;
using System.Text.Json;
using CouchSubs.Core;
using CouchSubs.Core.LgTv;
using CouchSubs.RemotePlay;
using Xunit;

namespace CouchSubs.Shell.Tests;

/// <summary>
/// Kopma bu bilgisayarın kendi ağındansa Xbox'ın yeniden bağlanma hakkı (#1252) harcanmaz (CS-FP6D4M). Ortak deneme dosyası
/// device-network.json'un <c>xbox</c> bölümü (Mac/iPhone <c>DeviceNetworkTests</c>, Android <c>DeviceNetworkTest</c>).
/// </summary>
public sealed class XboxDeviceNetworkTests
{
    private static JsonElement Fixture([CallerFilePath] string source = "") => JsonDocument.Parse(File.ReadAllText(
        Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "..", "core", "Tests", "CouchSubsCoreTests", "Fixtures", "device-network.json"))).RootElement;

    [Fact]
    public void FixtureCases()
    {
        var cases = Fixture().GetProperty("xbox").EnumerateArray().ToList();
        Assert.NotEmpty(cases);
        foreach (var item in cases)
        {
            long now = 0;
            long? since = null;
            var plan = new XboxRetryPlan(() => now);
            var index = -1;
            foreach (var step in item.GetProperty("steps").EnumerateArray())
            {
                var label = $"{item.GetProperty("name").GetString()} #{++index}";
                now = step.GetProperty("at").GetInt64();
                if (step.TryGetProperty("picture", out _))
                {
                    plan.PictureArrived();
                    since = now;
                    continue;
                }
                var delay = plan.Failed(step.TryGetProperty("permanent", out var permanent) && permanent.GetBoolean(),
                    noFirstFrame: step.GetProperty("fail").GetString() == "noFirstFrame", streamedMs: now - since,
                    reason: step.GetProperty("message").GetString(), deviceNetwork: step.GetProperty("device").GetBoolean());
                since = null;
                var expected = step.GetProperty("expect");
                int? wanted = expected.GetProperty("delay") is { ValueKind: JsonValueKind.Number } number ? number.GetInt32() : null;
                Assert.True(wanted == delay, $"{label}: {delay}");
                Assert.True(expected.GetProperty("deviceAttempt").GetInt32() == plan.DeviceNetworkAttempt, label);
                Assert.True(expected.GetProperty("dropLimit").GetBoolean() == plan.DropLimitReached, label);
                Assert.True(expected.GetProperty("deviceLimit").GetBoolean() == plan.DeviceNetworkLimitReached, label);
            }
        }
    }

    [Fact]
    public void AnswersFromTheXboxAreNeverThisComputersNetwork()
    {
        Assert.False(XboxStop.CanBeDeviceNetwork("Xbox service HTTP 409: InUse"));
        Assert.False(XboxStop.CanBeDeviceNetwork("Xbox service HTTP 500: {\"code\":\"X1\"}"));
        Assert.False(XboxStop.CanBeDeviceNetwork("Timed out waiting for Cloud Streaming Service to be ready"));
        Assert.True(XboxStop.CanBeDeviceNetwork("Xbox'tan 12 sn'dir görüntü gelmiyor"));
        Assert.True(XboxStop.CanBeDeviceNetwork("fetch failed"));
        Assert.True(XboxStop.CanBeDeviceNetwork(null));
    }

    [Fact]
    public void StopTextBlamesThisComputersNetwork()
    {
        Assert.Equal("Bu bilgisayarın ağ bağlantısı sık sık kopuyor ya da geri gelmiyor. Wi-Fi kullanıyorsanız modeme yaklaşın ya da modemin 5 GHz ağına geçin, kabloluysa kabloyu kontrol edin. Düzelmezse modemi ve bilgisayarı yeniden başlatın, sonra Yeniden bağlan'a basın.",
            XboxStop.Message(Localizer.ForLanguage("tr"), "Xbox'tan 12 sn'dir görüntü gelmiyor", deviceNetwork: true));
        Assert.Equal(Localizer.ForLanguage("en")[XboxStop.DroppedStopped], XboxStop.Message(Localizer.ForLanguage("en"), "x", dropped: true));
    }

    /// PS5'te yeniden deneme kuralı değişmez, yalnız neden doğru yazar; ağ sağlamken bugünkü metin kalır.
    [Fact]
    public void Ps5StatusTextNamesThisComputersNetwork()
    {
        var text = Localizer.ForLanguage("tr");
        const string lost = "Bu bilgisayarın ağ bağlantısı koptu. Bağlantı dönünce kendiliğinden yeniden bağlanılacak.";
        foreach (var kind in Enum.GetValues<DisconnectKind>())
        {
            var state = SessionState.Disconnected(kind);
            var network = kind is DisconnectKind.Network or DisconnectKind.NotFound or DisconnectKind.Unreachable or DisconnectKind.ReconnectGaveUp or DisconnectKind.Other;
            Assert.Equal(network ? DeviceNetworkDrop.Event.NetworkDrop : DeviceNetworkDrop.Event.OtherDisconnect, AppController.DeviceNetworkEvent(state));
            Assert.Equal(kind == DisconnectKind.ReconnectGaveUp ? text[DeviceNetworkText.Stopped] : network ? lost : AppController.StatusText(state, true, text),
                AppController.StatusText(state, true, text, deviceNetwork: true));
        }
        Assert.Equal("PS5'e ulaşılamıyor. PS5 ağa dönünce kendiliğinden bağlanacak.",
            AppController.StatusText(SessionState.Disconnected(DisconnectKind.Unreachable), true, text));
    }

    /// Ana ekran: Xbox'ta neden bilgisayarın ağıysa başına "Xbox bağlantısı yeniden deneniyor" gelmez.
    [Fact]
    public async Task XboxStatusShowsTheNetworkTextAlone()
    {
        var store = new MemoryStore();
        store.Save(StoreKeys.ConsoleKind, (GameConsoleKind?)GameConsoleKind.Xbox);
        store.Save(StoreKeys.XboxToken, "{}");
        store.Save(StoreKeys.XboxConsole, new XboxConsole("F4", "Xbox", "XboxSeriesX", true));
        var settings = new MemorySettings();
        settings.Save(new UserSettings { Output = SubtitleOutput.Computer });
        var xbox = new FakeXbox([]);
        var controller = AppControllerTests.Make(new FakeServices { Xbox = xbox }, store, settings);
        try
        {
            await controller.StartAsync();
            xbox.Streams[0].Stream.Emit(SessionState.Disconnected(DisconnectKind.Other, DeviceNetworkText.Lost));
            Assert.Equal(DeviceNetworkText.Lost, controller.Ps5StatusText);
            xbox.Streams[0].Stream.Emit(SessionState.Disconnected(DisconnectKind.Other, "No picture from the Xbox. Reconnecting…"));
            Assert.Equal("Retrying the Xbox connection: No picture from the Xbox. Reconnecting…", controller.Ps5StatusText);
        }
        finally { controller.Dispose(); }
    }
}
