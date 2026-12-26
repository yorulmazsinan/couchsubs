// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// Gelişmiş okuyucuyu (Windows'ta PP-OCRv6) yedek okuyucuyla (Windows'un yazı tanıması) saran okuyucu.
/// <list type="bullet">
/// <item>Gelişmiş okuma <see cref="SerialWorker"/>'da yapılır; kare onu kısa bir süre bekler (<see
/// cref="AdvancedReaderGuard.SubtitleWaitMs"/>), yetişmezse yedekle okunur. Eskiden kare, süren okumanın bitmesini 10 sn
/// bekliyordu (#1958).</item>
/// <item>Okuma hata verirse (ör. sürücü sıfırlanınca ya da uykudan dönünce DirectML'in "device removed" hatası) o kare
/// yedekle okunur.</item>
/// <item>Okumalar süreklilikle yavaşsa ya da art arda hata verirse <see cref="AdvancedReaderGuard"/> gelişmiş okuyucuyu
/// bırakır: <c>release</c> çağrılır, bundan sonra yalnız yedek okur. Karar ortaktır; öbür okuyucu ve yeniden kurulan hat da uyar.</item>
/// <item>Ekran kartı kilitlenir ya da sıfırlanırsa (<see cref="GraphicsCardGuard"/>, #1966) kart ilk hatada bırakılır; hat
/// yeniden kurulup gelişmiş okuyucu işlemcide açılana kadar yedek okur (<see cref="Reopens"/>).</item>
/// </list>
/// Yedek yoksa (bilgisayarda hiç yazı tanıma dili yok) yavaş okuyucu bırakılmaz; yavaş okuma hiç okumamaktan iyidir.
/// </summary>
/// <param name="worker">Gelişmiş okumaların sırası; aynı oturumu paylaşan okuyucularda ortaktır.</param>
/// <param name="release">Gelişmiş okuyucunun oturumlarını bırakır; beklememeli.</param>
/// <param name="device">Gelişmiş okuyucunun çalıştığı yer, günlük için ("ekran kartı" ya da "işlemci").</param>
/// <param name="card">Gelişmiş okuyucu ekran kartında çalışıyorsa o kart; işlemcide null.</param>
public sealed class FallbackTextReader(ITextReader primary, ITextReader? fallback, AdvancedReaderGuard guard, SerialWorker worker,
                                       Action? release = null, string? device = null, GraphicsCard? card = null) : ITextReader
{
    /// <summary>Gelişmiş okuyucunun çalıştığı yer (bkz. SessionSummary.Ocr).</summary>
    public string? Device => device;

    /// <summary>Gelişmiş okuyucu bırakılırsa okuyacak yedek var.</summary>
    public bool HasFallback => fallback is not null;

    /// <summary>Gelişmiş okuyucu bırakıldı; okumalar yedekle yapılıyor.</summary>
    public bool FellBack => guard.Current switch
    {
        AdvancedReaderGuard.State.Trusted => false,
        AdvancedReaderGuard.State.Slow => HasFallback,
        _ => true,
    };

    /// <summary>
    /// Oturumu kapandı ama gelişmiş okuyucu bırakılmadı (ekran kartı bırakıldı): hat yeniden kurulursa işlemcide açılır.
    /// </summary>
    public bool Reopens => worker.IsClosed && guard.Current == AdvancedReaderGuard.State.Trusted;

    public string Read(Frame image) => ReadLines(image, deep: true).Text;

    public string Read(Frame image, bool deep) => ReadLines(image, deep).Text;

    public Reading ReadLines(Frame image, bool deep) => Run(reader => reader.ReadLines(image, deep), subtitle: true);

    /// <summary>"Ekranı çevir" ve ek alan okuması da aynı yedekle (bkz. <see cref="ITextReader.ReadScreen"/>).</summary>
    public Reading ReadScreen(Frame image) => Run(reader => reader.ReadScreen(image), subtitle: false);

    private Reading Run(Func<ITextReader, Reading> read, bool subtitle)
    {
        if (FellBack) return Secondary(read);
        var wait = !HasFallback ? AdvancedReaderGuard.NoFallbackWaitMs
            : subtitle ? AdvancedReaderGuard.SubtitleWaitMs : AdvancedReaderGuard.ScreenWaitMs;
        try
        {
            if (worker.TryRun(() => Attempt(read, subtitle), wait, out var reading)) return reading ?? Secondary(read);
        }
        catch (ObjectDisposedException)
        {
            // Oturumu öbür okuyucu bıraktı ya da ayarda Windows seçildi; hata sayılmaz.
            return Secondary(read);
        }
        var running = worker.RunningMs;
        if (card is not null && running >= AdvancedReaderGuard.EndlessReadMs)
        {
            LeaveCard(card, loss: null, running, running: true);
            return Secondary(read);
        }
        var reason = guard.Late(running, out var first);
        if (reason is not null) Leave(reason);
        else if (first)
            SubtitleLog.Write($"gelişmiş yazı tanıma {wait} ms'de yetişmedi, kare "
                              + $"{(HasFallback ? "Windows'un yazı tanımasıyla okundu" : "okunamadı")} (oturumda ilk kez)");
        return Secondary(read);
    }

    /// <summary>
    /// <see cref="SerialWorker"/> iş parçacığında: okur, süresini ve hatasını sayar. Kare beklemeyi bırakmış olsa da sayılır;
    /// yoksa yavaş okumalar ölçülmezdi. Hata verdiyse null.
    /// </summary>
    private Reading? Attempt(Func<ITextReader, Reading> read, bool subtitle)
    {
        var started = guard.Now();
        if (card is not null) guard.Cards.Reading();
        Reading reading;
        try
        {
            reading = read(primary);
        }
        catch (Exception error)
        {
            Failed(error, guard.Now() - started);
            return null;
        }
        var ms = guard.Now() - started;
        if (card is not null && ms >= AdvancedReaderGuard.EndlessReadMs) LeaveCard(card, loss: null, ms);
        // Kapatılmış oturumun arkada biten okuması yeni okuyucunun (ör. işlemcidekinin) sürelerine karışmaz.
        else if (!worker.IsClosed && guard.Completed(ms, subtitle) is { } reason) Leave(reason);
        return reading;
    }

    /// <summary>
    /// Ekran kartı kilitlendi ya da sıfırlandı. Önce oturum bırakılır, sonra haber verilir: hat yeniden kurulurken eski oturum
    /// önbellekte kalmışsa yeniden kullanılırdı.
    /// </summary>
    private void LeaveCard(GraphicsCard card, DeviceLoss? loss, long ms, bool running = false)
    {
        // Süren okuma her karede yeniden bildirilmesin; kart zaten bırakıldıysa yalnız yeni bilgi (kaybın kodu) yazılır.
        if (guard.Cards.Left && loss is null) return;
        if (!guard.Cards.Trouble(card, loss, ms, running).First) return;
        Release();
        guard.CardLeft();
    }

    private Reading Secondary(Func<ITextReader, Reading> read) => fallback is null ? Reading.Empty : read(fallback);

    /// <summary>Gelişmiş okuyucu yavaş bulundu.</summary>
    private void Leave(string reason)
    {
        var name = $"gelişmiş yazı tanıma ({device ?? "aygıt bilinmiyor"}) yavaş kaldı: {reason}; ";
        if (fallback is null)
        {
            SubtitleLog.Write(name + "Windows'un yazı tanıması yok (dil paketi eksik), gelişmiş okuma sürüyor");
            return;
        }
        SubtitleLog.Write(name + $"Windows'un yazı tanıması okuyor{(fallback.RecognizerLanguage is { } language ? $" (dil: {language})" : "")}, "
                          + "uygulama kapanana ya da ayarda yeniden seçilene kadar");
        Release();
    }

    private void Failed(Exception error, long ms)
    {
        // Sıfırlanan kartta sonraki okumalar da hata verir ve aygıt yeniden açılınca süreç çökebilir (#1966): beklenmez.
        if (card is not null && DeviceLosses.Find(error, ms) is { } loss)
        {
            LeaveCard(card, loss, ms);
            return;
        }
        if (worker.IsClosed || guard.Failed() is not { } count) return;
        var reason = $"{error.GetType().Name}: {SubtitleLog.Excerpt(error.Message)}";
        if (count < AdvancedReaderGuard.FailureLimit)
        {
            SubtitleLog.Write($"gelişmiş yazı tanıma hata verdi ({count}/{AdvancedReaderGuard.FailureLimit}), kare yedekle okundu; {reason}");
            return;
        }
        SubtitleLog.Write(fallback is null
            ? $"gelişmiş yazı tanıma {count} kez art arda hata verdi, bırakıldı; Windows'un yazı tanıması da yok (dil paketi eksik), okuma yapılamıyor; {reason}"
            : $"gelişmiş yazı tanıma {count} kez art arda hata verdi, bırakıldı; bu oturumun geri kalanında Windows'un yazı tanıması okuyor; {reason}");
        Release();
    }

    private void Release()
    {
        try
        {
            release?.Invoke();
        }
        catch (Exception error)
        {
            SubtitleLog.Write($"gelişmiş yazı tanıma bırakılırken hata: {error.GetType().Name}");
        }
    }
}
