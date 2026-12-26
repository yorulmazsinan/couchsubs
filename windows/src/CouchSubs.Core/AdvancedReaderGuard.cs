// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// Gelişmiş yazı tanımanın (PP-OCRv6) bu bilgisayarda kullanılıp kullanılmayacağının kararı. Uygulamada tektir: altyazı
/// hattı ile ek alanların okuyucusu aynı kararı paylaşır ve okuma hattı yeniden kurulunca karar kaybolmaz. #1958: zayıf
/// bilgisayarda okuma 2,3–4,5 sn (ilki 10 sn'den uzun) sürüyordu; yalnız art arda hata sayıldığı ve sayaç her yeni hatta
/// sıfırlandığı için gelişmiş okuyucu hiç bırakılmıyor, altyazı gelmiyordu.
///
/// İki karar vardır:
/// <list type="bullet">
/// <item><see cref="State.Slow"/>: okumalar süreklilikle yavaş. Uygulama açık kaldıkça ya da kullanıcı ayarda okuyucuyu
/// yeniden seçene kadar (<see cref="Forget"/>) hatırlanır. Yavaşlığın nedeni bilgisayarın kendisidir; her başlatmada yeniden
/// denemek modeli yeniden yükletir ve altyazıyı yine ~20 sn geciktirirdi. Diske yazılmaz: neden geçici de olabilir (o sırada
/// çalışan başka bir program, sürücü güncellemesi), uygulama yeniden açılınca bir kez daha denenir.</item>
/// <item><see cref="State.Failing"/>: okumalar art arda hata verdi (ör. DirectML "device removed"). Yalnız bu çeviri oturumu
/// için geçerlidir; yeni oturum (<see cref="NewSession"/>) yeniden dener.</item>
/// </list>
/// Ekran kartının kilitlenmesi ya da sıfırlanması bunlardan ayrıdır (<see cref="GraphicsCardGuard"/>, #1966): kart bırakılır,
/// gelişmiş okuyucu işlemcide baştan denenir (<see cref="CardLeft"/>). İşlemcide de yavaşsa yukarıdaki kural işler.
/// </summary>
/// <param name="clock">Milisaniye saati; verilmezse <see cref="AwakeClock"/> (uykuda geçen süre okumaya sayılmaz).</param>
/// <param name="cards">Ekran kartı kararı; verilmezse yalnız bellekte tutulur.</param>
public sealed class AdvancedReaderGuard(Func<long>? clock = null, GraphicsCardGuard? cards = null)
{
    /// <summary>
    /// Altyazı karesi gelişmiş okumayı en çok bu kadar bekler, sonra Windows'un yazı tanımasıyla (~110 ms) okunur. Olağan
    /// okuma 45–115 ms; ekran kartı oyunla paylaşılınca 200–500 ms. Önünde süren bir ek alan okuması olsa da sığar.
    /// </summary>
    public const int SubtitleWaitMs = 1_000;
    /// <summary>Ek alanlar, telefon ve "Ekranı çevir": alan büyük, yazı çok olabilir; altyazıyı bekletmediği için sınır geniş.</summary>
    public const int ScreenWaitMs = 5_000;
    /// <summary>Dönülecek Windows okuyucusu yoksa (hiç dil paketi yok) beklemekten başka yol yoktur; takılan okumada sınır.</summary>
    public const int NoFallbackWaitMs = 10_000;

    /// <summary>
    /// Altyazı okuması bundan uzunsa yavaş sayılır: olağan en kötü değerin (500 ms) iki katı. Satır iki okumayla kararlı
    /// sayıldığı için bu hızda çeviri 2 sn'yi aşar; kısa altyazılar ekrandan kalkmış olur.
    /// </summary>
    public const int SlowReadMs = 1_000;
    /// <summary>Ortancası alınan son altyazı okumaları: tek tük takılma (yükleme ekranı, sekme değişimi) kararı etkilemez.</summary>
    public const int Window = 7;
    /// <summary>Ortancanın <see cref="SlowReadMs"/>'yi aşması için gereken yavaş okuma (<see cref="Window"/>'un çoğunluğu).</summary>
    private const int Majority = (Window / 2) + 1;
    /// <summary>Ortanca bu kadar süre yavaş kalmalı. Bu arada kareler Windows okuyucusuyla okunduğu için beklemek altyazıyı kesmez.</summary>
    public const int SustainedMs = 10_000;
    /// <summary>
    /// Oturumun ilk okumaları ortancaya girmez: DirectML modeli ilk okumalarda derler. Uzun süremez; <see cref="EndlessReadMs"/>
    /// ısınmada da geçerlidir.
    /// </summary>
    public const int WarmUpReads = 2;
    /// <summary>
    /// Tek bir okuma bu kadar sürdüyse (bitmemiş olsa da) karar için yeter: olağan en kötü değerin 20 katı; eskiden kilidin
    /// bırakıldığı süre. #1958'deki ilk okumalar 15 sn'yi aşıyordu.
    /// </summary>
    public const int EndlessReadMs = 10_000;
    /// <summary>Art arda bu kadar okuma hatasında gelişmiş okuyucu oturumun geri kalanında bırakılır.</summary>
    public const int FailureLimit = 3;

    public enum State { Trusted, Slow, Failing }

    private readonly object gate = new();
    private readonly Queue<(long Started, long Ms)> window = new();
    private State state;
    private int reads;
    private int late;
    private int failures;
    private long? slowSince;

    /// <summary>Karar değişti (gelişmiş okuyucu ya da ekran kartı bırakıldı). Okuyan iş parçacığında gelir.</summary>
    public event Action? Changed;

    /// <summary>Gelişmiş okuyucu ekran kartında çalışabilir mi.</summary>
    public GraphicsCardGuard Cards { get; } = cards ?? new GraphicsCardGuard();

    /// <summary>Okuma sürelerinin ölçüldüğü saat.</summary>
    public Func<long> Now { get; } = clock ?? AwakeClock.Now;

    public State Current { get { lock (gate) return state; } }

    /// <summary>Gelişmiş okuyucu bu bilgisayarda yavaş bulundu.</summary>
    public bool IsSlow => Current == State.Slow;

    /// <summary>Çeviri yeniden başladı: hata kararı ve sayaçlar silinir, "yavaş" kararı kalır.</summary>
    public void NewSession()
    {
        lock (gate)
        {
            if (state == State.Failing) state = State.Trusted;
            Restart();
        }
    }

    /// <summary>Kullanıcı ayarda okuyucuyu yeniden seçti: gelişmiş okuyucu baştan denenir.</summary>
    public void Forget()
    {
        Cards.Forget();
        lock (gate)
        {
            state = State.Trusted;
            Restart();
        }
    }

    /// <summary>
    /// Ekran kartı bırakıldı, oturumu kapatıldı: gelişmiş okuyucu işlemcide baştan denensin diye karttaki süreler ve varsa
    /// onlardan çıkan karar silinir, hattı yeniden kurması için uygulamaya haber verilir.
    /// </summary>
    public void CardLeft()
    {
        lock (gate)
        {
            state = State.Trusted;
            Restart();
        }
        Changed?.Invoke();
    }

    // gate altında.
    private void Restart()
    {
        window.Clear();
        reads = late = failures = 0;
        slowSince = null;
    }

    /// <summary>
    /// Yeni kurulan hat gelişmiş okuyucuyu açsın mı. Dönülecek okuyucu yoksa karar ne olursa olsun açılır (yavaş okuma, hiç
    /// okumamaktan iyidir); hata sayacı o zaman baştan başlar.
    /// </summary>
    public bool Opens(bool hasFallback)
    {
        lock (gate)
        {
            if (hasFallback) return state == State.Trusted;
            if (state == State.Failing)
            {
                state = State.Trusted;
                Restart();
            }
            return true;
        }
    }

    /// <summary>Bir okuma bitti (çağıran beklemeyi bırakmış olsa da).</summary>
    /// <param name="ms">Yalnız okumanın süresi; sırada bekleme sayılmaz.</param>
    /// <param name="subtitle">Altyazı okuması mı. Ek alan okumalarında yazı çok olabildiği için onlar ortancaya girmez.</param>
    /// <returns>Karar şimdi verildiyse günlüğe yazılacak nedeni; değilse null.</returns>
    public string? Completed(long ms, bool subtitle)
    {
        string? reason = null;
        lock (gate)
        {
            failures = 0;
            if (state != State.Trusted) return null;
            reads++;
            if (ms >= EndlessReadMs) reason = Decide($"tek okuma {ms} ms sürdü (sınır {EndlessReadMs} ms)");
            else if (subtitle && reads > WarmUpReads)
            {
                var ended = Now();
                window.Enqueue((ended - ms, ms));
                if (window.Count > Window) window.Dequeue();
                if (window.Count(read => read.Ms > SlowReadMs) < Majority) slowSince = null;
                else
                {
                    slowSince ??= window.First(read => read.Ms > SlowReadMs).Started;
                    if (ended - slowSince.Value >= SustainedMs)
                        reason = Decide($"son {window.Count} okumanın ortancası {Median()} ms (sınır {SlowReadMs} ms)");
                }
            }
        }
        if (reason is not null) Changed?.Invoke();
        return reason;
    }

    /// <summary>Kare süresinde okunamadı; süren okuma <paramref name="runningMs"/>'dir bitmedi.</summary>
    /// <param name="first">Oturumda ilk kez mi (günlüğe bir kez yazılır).</param>
    /// <returns><see cref="Completed"/> ile aynı.</returns>
    public string? Late(long runningMs, out bool first)
    {
        string? reason = null;
        lock (gate)
        {
            first = false;
            if (state != State.Trusted) return null;
            first = ++late == 1;
            if (runningMs >= EndlessReadMs) reason = Decide($"süren okuma {runningMs} ms'dir bitmedi (sınır {EndlessReadMs} ms)");
        }
        if (reason is not null) Changed?.Invoke();
        return reason;
    }

    /// <summary>Okuma hata verdi.</summary>
    /// <returns>Art arda kaçıncı hata; gelişmiş okuyucu zaten bırakıldıysa null.</returns>
    public int? Failed()
    {
        int count;
        lock (gate)
        {
            if (state != State.Trusted) return null;
            count = ++failures;
            if (count >= FailureLimit) state = State.Failing;
        }
        if (count >= FailureLimit) Changed?.Invoke();
        return count;
    }

    // gate altında.
    private string Decide(string reason)
    {
        state = State.Slow;
        return $"{reason}, {reads} okuma, {late} kare yetişmedi";
    }

    private long Median()
    {
        var sorted = window.Select(read => read.Ms).Order().ToArray();
        return sorted[sorted.Length / 2];
    }
}
