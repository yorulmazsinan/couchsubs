// SPDX-License-Identifier: AGPL-3.0-only

using CouchSubs.Core;
using CouchSubs.Core.LgTv;

namespace CouchSubs.Shell.Tests;

/// <summary>
/// Android 11+ kablosuz hata ayıklama formu (#1433): adres, eşleme penceresinin adresi ve kod denetlenir; kurulum ağ taranmadan
/// formdaki adres ve portla, ilk kurulumda eşleme koduyla başlar (Mac, iPhone ve Android ile aynı kural).
/// </summary>
public class AndroidWirelessTests
{
    [Fact]
    public void FormNeedsThePortOfWirelessDebugging()
    {
        Assert.Equal(AndroidWireless.NeedPortMessage, AndroidWireless.Parse("192.168.1.13", "", "").Problem);
        Assert.Equal(AndroidWireless.NeedPortMessage, AndroidWireless.Parse("", "", "").Problem);
    }

    [Fact]
    public void AlreadyPairedTvNeedsNoCode() =>
        Assert.Equal(new AndroidWireless("192.168.1.13", 46873), AndroidWireless.Parse(" 192.168.1.13:46873 ", "", "").Request);

    [Fact]
    public void CodeNeedsThePairingWindowAndSixDigits()
    {
        Assert.Equal(AndroidWireless.NeedPairPortMessage, AndroidWireless.Parse("192.168.1.13:46873", "", "482913").Problem);
        Assert.Equal(AndroidWireless.NeedCodeMessage, AndroidWireless.Parse("192.168.1.13:46873", "192.168.1.13:37099", "4829").Problem);
        var request = AndroidWireless.Parse("192.168.1.13:46873", "192.168.1.13:37099", "482 913").Request;
        Assert.Equal(new AndroidWireless("192.168.1.13", 46873, 37099, "482913"), request);
        Assert.True(request!.Pairs);
        // Yalnız port yazılırsa TV'nin adresi kullanılır.
        Assert.Equal(37099, AndroidWireless.Parse("192.168.1.13:46873", "37099", "482913").Request?.PairPort);
    }

    [Fact]
    public async Task WirelessFormInstallsWithoutScanningAndKeepsTheTv()
    {
        var services = new FakeServices();
        services.Bundled[TvBrand.AndroidTv] = new BundledTvApp("couchsubs-androidtv_0.9.129.apk", "0.9.129");
        var store = new MemoryStore();
        var controller = AppControllerTests.Make(services, store);
        await controller.PairAsync(new LgTv("TCL 65C8L", "192.168.1.13", TvBrand.AndroidTv));
        // 5555 kapalı: hata ayıklama kapalı görünür, form çıkar.
        Assert.Equal(TvAppKind.DevModeOff, controller.TvApp.Kind);

        Assert.Equal(AndroidWireless.NeedPortMessage, await controller.InstallAndroidTvWirelessAsync("192.168.1.13", "", ""));
        Assert.Null(await controller.InstallAndroidTvWirelessAsync("192.168.1.13:46873", "192.168.1.13:37099", "482913"));
        Assert.Equal(new TvAppState(TvAppKind.UpToDate, "0.9.129"), controller.TvApp);
        Assert.Equal(new AndroidWireless("192.168.1.13", 46873, 37099, "482913"), services.AndroidWirelessRequests.Last());
        Assert.Equal("192.168.1.13", store.Load<LgTv>(StoreKeys.Tv)?.Host);

        // Sonraki denetim formsuz: istek bir kerelikti (kod yeniden gönderilmez).
        services.AndroidHosts.Add("192.168.1.13");
        await controller.ReinstallTvAppAsync();
        Assert.Null(services.AndroidWirelessRequests.Last());
    }
}
