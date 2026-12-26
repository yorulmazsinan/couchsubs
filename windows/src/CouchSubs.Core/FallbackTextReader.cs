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
/// </list>
/// Yedek yoksa (bilgisayarda hiç yazı tanıma dili yok) yavaş okuyucu bırakılmaz; yavaş okuma hiç okumamaktan iyidir.
/// </summary>
/// <param name="worker">Gelişmiş okumaların sırası; aynı oturumu paylaşan okuyucularda ortaktır.</param>
/// <param name="release">Gelişmiş okuyucunun oturumlarını bırakır; beklememeli.</param>
/// <param name="device">Gelişmiş okuyucunun çalıştığı yer, günlük için ("ekran kartı" ya da "işlemci").</param>
public sealed class FallbackTextReader(ITextReader primary, ITextReader? fallback, AdvancedReaderGuard guard, SerialWorker worker,
                                       Action? release = null, string? device = null) : ITextReader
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
        var reason = guard.Late(worker.RunningMs, out var first);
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
        Reading reading;
        try
        {
            reading = read(primary);
        }
        catch (Exception error)
        {
            Failed(error);
            return null;
        }
        if (guard.Completed(guard.Now() - started, subtitle) is { } reason) Leave(reason);
        return reading;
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

    private void Failed(Exception error)
    {
        if (guard.Failed() is not { } count) return;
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
