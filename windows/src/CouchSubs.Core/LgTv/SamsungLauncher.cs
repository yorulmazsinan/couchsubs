// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core.LgTv;

/// <summary>sdb <c>0 was_execute</c> yanıtının anlamı (TvInstall SamsungAppLaunch; Mac/iPhone SamsungSdbOpen, Android SdbOpen).</summary>
public enum SamsungSdbOpen
{
    /// <summary>TV yanıt verdi ama açmadı: "launch failed" dedi ya da yanıt anlaşılmadı.</summary>
    Failed,
    /// <summary>Uygulama kapalıydı, yeni açıldı ("app_id[…] launched").</summary>
    Launched,
    /// <summary>Uygulama zaten çalışıyordu, yalnız öne geldi ("app_id[…] resumed"); sayfa yeniden yüklenmez.</summary>
    Resumed,
    /// <summary>sdb'ye bağlanılamadı ya da bağlantı koptu: geliştirici modu kapalı, Host PC IP başka cihaz ya da TV o an ağda değil.</summary>
    Unreachable,
}

/// <summary>
/// Bekçinin Samsung'da TV uygulamasını açma yolu: önce geliştirici bağlantısı (sdb, <c>was_execute</c>), olmazsa uzaktan
/// kumanda bağlantısı (8002, ilk bağlantıda TV izin sorar). Samsung önplandaki uygulamayı söylemez; bekçi yalnız açar.
/// <para>
/// #1248 (beta.95, Samsung 2020): bilgisayar altyazı akışını "alındı gelmedi" diye kapattıktan sonra TV uygulaması hâlâ
/// çalışıyordu; <c>was_execute</c> her seferinde "resumed" diyordu (uygulama yalnız öne geliyor, sayfa yeniden yüklenmiyor
/// ve akışa bağlanmıyordu). "resumed" başarısız sayıldığı için bekçi 8002 yoluna düşüyor, TV "Samsung sunucusuna
/// bağlanılamıyor (AS400)" diyordu; düzelmesi için TV'yi fişten çekmek gerekiyordu. Artık "resumed" uygulamanın çalıştığı
/// sayılır, 8002'ye geçilmez: sayfaya kendisi yeniden bağlanması için <see cref="ResumeWait"/> kadar süre tanınır (TV
/// uygulaması 0.9.104'ten beri öne gelince akışı yeniden kurar), bağlanmazsa uygulama sdb ile kapatılıp yeniden açılır
/// (sayfa temiz yüklenir). Mac, iPhone ve Android ile aynı.
/// </para>
/// <para>
/// TV'nin adresi değişince (modem TV'ye yeni adres verdi; Samsung 55QN70F, 30 Kas): sdb kayıtlı eski adrese gidip
/// açamıyor, uzaktan kumanda yolu (<c>connectRemote</c>, TV'yi ağda yeniden bulur) TV'yi yeni adreste bulup açma komutunu
/// 8002'den gönderiyordu; Tizen 9.0 bu komutu sessizce yok sayıyor (#412), uygulama açılmıyordu. Bekçi de sdb'yi çeviri
/// bitene kadar eski adrese yöneltiyordu: kullanıcı TV'yi elle yeniden eklemek zorunda kalıyordu. Artık
/// <c>connectRemote</c> TV'yi yeni adreste bulduysa (<c>currentHost</c> değişti) 8002'den önce sdb yeni adreste bir kez
/// daha denenir.
/// </para>
/// <para>
/// sdb ile açıldığı bilinen TV'de arka plandaki bekçi kısa kesintide 8002'ye geçmez, TV uygulaması bağlıyken 8002 hiç açılmaz
/// (<see cref="SamsungRemoteRule"/>, #1862).
/// </para>
/// </summary>
/// <param name="openWithSdb">sdb ile açar; argüman true ise önce kapatır (<c>was_kill</c>).</param>
/// <param name="appConnected">TV uygulaması bilgisayara bağlı mı (altyazı akışı açık).</param>
/// <param name="currentHost">TV'nin şu an bilinen adresi (bekçinin yeniden bulucusundaki kayıt); sdb de bu adrese gitmeli.</param>
/// <param name="ask">Açma istendi mi (çeviri başlıyor, kullanıcı istedi), yoksa arka plandaki bekçinin denemesi mi.</param>
/// <param name="hasPermission">TV'nin uzaktan kumanda izni (jeton) saklı mı; yalnız günlük için.</param>
/// <param name="relocate">8002 açılmadan TV'yi ağda yeniden arar; yeni adreste bulunduysa true (<see cref="TvLocator.RelocateAsync"/>).</param>
public sealed class SamsungLauncher(Func<bool, Task<SamsungSdbOpen>> openWithSdb, Func<bool> appConnected,
                                    Func<Task<ITvControl>> connectRemote, TimeSpan? resumeWait = null, TimeSpan? poll = null,
                                    Action<string>? log = null, Func<string>? currentHost = null, SamsungOpenAsk? ask = null,
                                    Func<bool>? hasPermission = null, Func<Task<bool>>? relocate = null) : ITvControl
{
    /// <summary>"resumed"dan sonra TV uygulamasının kendiliğinden bağlanması için beklenen süre.</summary>
    public static readonly TimeSpan ResumeWait = TimeSpan.FromSeconds(10);

    private readonly TimeSpan wait = resumeWait ?? ResumeWait;
    private readonly TimeSpan every = poll ?? TimeSpan.FromMilliseconds(500);
    private readonly Action<string> write = log ?? SubtitleLog.Write;
    private readonly Func<string> host = currentHost ?? (() => "");
    private readonly SamsungOpenAsk asked = ask ?? new SamsungOpenAsk();

    public async Task LaunchAsync(string appId, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken = default)
    {
        if (await OpenWithDeveloperConnectionAsync(cancellationToken) is not { } sdb) return;
        var step = NextStep(sdb);
        if (step == SamsungRemoteStep.Wait && relocate is not null)
        {
            // Beklemeden önce: TV yeni adres almış olabilir (8002 açılmadan, izin sorulmadan aranır).
            var old = host();
            if (await relocate())
            {
                if (await OpenAtNewAddressAsync(old, cancellationToken) is not { } again) return;
                sdb = again;
                step = NextStep(sdb);
            }
        }
        var before = host();
        switch (step)
        {
            case SamsungRemoteStep.Connected:
                Note(SamsungRemoteRule.ConnectedLine(before));
                return;
            case SamsungRemoteStep.Wait:
                asked.Waited();
                Note(SamsungRemoteRule.WaitLine(before));
                throw new SamsungOpenWaitingException();
            default:
                Note(SamsungRemoteRule.RemoteLine(before, sdb, hasPermission?.Invoke() == true));
                break;
        }
        ITvControl connection;
        try { connection = await connectRemote(); }
        catch (Exception)
        {
            Note(SamsungRemoteRule.NoConnectionLine(before));
            throw;
        }
        using var remote = connection;
        var now = host();
        if (now != before)
        {
            if (await OpenAtNewAddressAsync(before, cancellationToken) is not { } again) return;
            sdb = again;
        }
        // TV izin sorarken uygulama kendisi bağlanmış olabilir: komut çalışan uygulamayı baştan başlatır (#1862).
        if (appConnected())
        {
            Note(SamsungRemoteRule.NotSentLine(now));
            return;
        }
        // TV'ye ulaşılıyor ama sdb'ye ulaşılamadı: sdb artık çalışmıyor sayılır, bekçi 8002'yi yine kullanır.
        if (sdb == SamsungSdbOpen.Unreachable) SamsungAppKnowledge.ForgetSdb(now);
        try { await remote.LaunchAsync(appId, parameters, cancellationToken); }
        catch (SsapException error) when (error.Reason == SamsungClient.AlreadyConnectedReason)
        {
            Note(SamsungRemoteRule.NotSentLine(now));
            return;
        }
        Note(SamsungRemoteRule.SentLine(now));
    }

    private SamsungRemoteStep NextStep(SamsungSdbOpen sdb) =>
        SamsungRemoteRule.Step(appConnected(), asked.Asked, sdb, SamsungAppKnowledge.OpensWithSdb(host()), asked.Waits);

    private void Note(string line) => SamsungAppKnowledge.Note(line, write);

    private Task<SamsungSdbOpen?> OpenAtNewAddressAsync(string old, CancellationToken cancellationToken)
    {
        write($"Samsung: TV yeni adreste bulundu ({old} → {host()}); geliştirici bağlantısı (sdb) yeni adreste deneniyor");
        return OpenWithDeveloperConnectionAsync(cancellationToken);
    }

    /// <summary>
    /// sdb ile açar. Açıldıysa ya da uygulama zaten çalışıyorsa ("resumed") null: uzaktan kumanda yolu denenmez. Açılamadıysa
    /// sonucu (Failed, Unreachable).
    /// </summary>
    private async Task<SamsungSdbOpen?> OpenWithDeveloperConnectionAsync(CancellationToken cancellationToken)
    {
        var result = await openWithSdb(false);
        if (result is SamsungSdbOpen.Launched or SamsungSdbOpen.Resumed) SamsungAppKnowledge.MarkSdb(host());
        switch (result)
        {
            case SamsungSdbOpen.Launched:
                return null;
            case SamsungSdbOpen.Resumed:
                if (await WaitForConnectionAsync(cancellationToken)) return null;
                write($"Samsung: TV uygulaması çalışıyordu (resumed) ama {wait.TotalSeconds:0} sn'de bağlanmadı; kapatılıp yeniden açılıyor");
                var restarted = await openWithSdb(true);
                if (restarted != SamsungSdbOpen.Launched)
                    write($"Samsung: TV uygulaması kapatılıp açılamadı ({restarted.ToString().ToLowerInvariant()}); uzaktan kumanda yolu denenmiyor, bekçi yeniden dener");
                return null;
            default:
                return result;
        }
    }

    /// <summary>TV uygulaması <see cref="ResumeWait"/> içinde bağlandıysa true.</summary>
    private async Task<bool> WaitForConnectionAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < deadline)
        {
            if (appConnected()) return true;
            await Task.Delay(every, cancellationToken);
        }
        return appConnected();
    }

    public Task<string> ForegroundAppIdAsync(CancellationToken cancellationToken = default) => Task.FromResult("");

    public void Dispose() { }
}
