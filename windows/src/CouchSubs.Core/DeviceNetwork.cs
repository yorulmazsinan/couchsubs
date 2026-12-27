// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// Bu cihazın ev ağı koptu mu, ne zaman döndü ve konsol bağlantısının kopması bundan mı (CS-FP6D4M). Kurallar Mac/iPhone'daki
/// CouchSubsCore <c>DeviceNetwork.swift</c> ve Android'deki <c>core/DeviceNetwork.kt</c> ile aynı; ortak deneme dosyası
/// Fixtures/device-network.json.
/// <para>Telefonun Wi-Fi'ı her birkaç dakikada bir ~10 sn kesiliyordu; uygulama "Xbox bağlantısı koptu, Xbox'ı kabloyla
/// bağlayın" diyor, sessiz yeniden bağlanma hakkını (#1252) ağ henüz dönmeden harcıyor ve yayını durduruyordu. Karar görüntü
/// kesildikten ~12 sn sonra verilir, ağ o ana kadar dönmüş olabilir; bu yüzden son kesintinin başı ve sonu saklanır.</para>
/// </summary>
public sealed class DeviceNetworkState
{
    /// <summary>Kesinti son kareden en çok bu kadar önce başlamış olabilir: son kareler arabellekten gelir, sistem bildirimi
    /// de geciktiği için zamanlar tam örtüşmez.</summary>
    public const long LeadMs = 5000;
    /// <summary>Ağ döndükten sonra yeniden denemeden önce beklenen süre (adres var, yönlendirme ve DNS henüz hazır olmayabilir).</summary>
    public const long ReturnSettleMs = 2000;
    /// <summary>Ağ yokken adreslere bu aralıkla yeniden bakılır.</summary>
    public const long PollMs = 1000;
    /// <summary>Ağ bu sürede dönmezse yeniden bağlanma bırakılır (PS5'in ağ denemelerindeki 15 dk sınırıyla aynı).</summary>
    public const long MaxWaitMs = 900_000;
    /// <summary>
    /// Kopma bu cihazın ağından olduğunda Xbox'a sessiz yeniden bağlanma sınırı: <see cref="RetryWindowMs"/> (30 dk) içinde en
    /// çok bu kadar. Wi-Fi'ı 1-2 dakikada bir gidip gelen kullanıcıda #1252'nin iki hakkı üç dakikada bitiyordu; sınırsız da
    /// değildir, her deneme Xbox'ta "uzaktan yürütme" bildirimi çıkarır.
    /// </summary>
    public const int MaxRetries = 10;
    public const long RetryWindowMs = 1_800_000;

    /// <param name="ReturnedMs">Ağ döndüyse anı; hâlâ yoksa null.</param>
    public readonly record struct Interruption(long LostMs, long? ReturnedMs = null)
    {
        public long Seconds(long nowMs) => Math.Max(0, (ReturnedMs ?? nowMs) - LostMs) / 1000;
    }

    public enum RetryStepKind { Ready, Wait, GiveUp }

    /// <param name="Ms"><see cref="RetryStepKind.Wait"/>: beklenecek süre.</param>
    public readonly record struct RetryStep(RetryStepKind Kind, long Ms = 0);

    /// <summary>Son kesinti. Kesintiler sırayla geldiği için karar yalnız sonuncuya bakar: o ilgisizse öncekiler de ilgisizdir.</summary>
    public Interruption? Outage { get; private set; }

    /// <summary>Ağ en az bir kez görüldü. Adresi hiç okunamayan cihazda "ağ yok" denmez.</summary>
    private bool seen;

    public bool IsOffline => Outage is { ReturnedMs: null };

    /// <param name="online">Cihazın ev ağında adresi var.</param>
    /// <returns>Durum değişti mi.</returns>
    public bool Update(bool online, long nowMs)
    {
        if (online)
        {
            seen = true;
            if (!IsOffline) return false;
            Outage = Outage!.Value with { ReturnedMs = nowMs };
            return true;
        }
        if (!seen || IsOffline) return false;
        Outage = new Interruption(nowMs);
        return true;
    }

    /// <summary>
    /// Bu kopma cihazın kendi ağından mı; öyleyse kesinti. Görüntü geldiyse kesinti son kare sıralarında ya da sonra başlamış
    /// olmalı; gelmediyse deneme sürerken ağ yok olmalı.
    /// </summary>
    /// <param name="lastFrameMs">Bağlantının son karesi (kare gelmediyse ya da <paramref name="attemptMs"/>'ten eskiyse sayılmaz).</param>
    /// <param name="attemptMs">Bağlantı denemesinin başı.</param>
    public Interruption? Cause(long? lastFrameMs, long attemptMs)
    {
        if (Outage is not { } last) return null;
        if (lastFrameMs is not { } frame || frame < attemptMs)
            return (last.ReturnedMs ?? long.MaxValue) >= attemptMs ? last : null;
        if (last.LostMs >= frame - LeadMs) return last;
        // Görüntü "ağ yok" derken de geldi: okunan adresler konsola giden yolu göstermiyor. Ağ yeniden görülene dek sayılmaz.
        if (last.ReturnedMs is null)
        {
            Outage = null;
            seen = false;
        }
        return null;
    }

    /// <summary>Yeniden denemeden önce: ağ varsa hemen, yoksa dönene kadar (en çok <see cref="MaxWaitMs"/>) beklenir.</summary>
    public RetryStep NextRetryStep(long waitingSinceMs, long nowMs)
    {
        if (Outage is not { } last) return new(RetryStepKind.Ready);
        if (last.ReturnedMs is not { } returned)
            return nowMs - waitingSinceMs >= MaxWaitMs ? new(RetryStepKind.GiveUp) : new(RetryStepKind.Wait, PollMs);
        var left = returned + ReturnSettleMs - nowMs;
        return left > 0 ? new(RetryStepKind.Wait, left) : new(RetryStepKind.Ready);
    }

    // Günlük satırları (dört platformda aynı biçim).

    /// <summary>Kopma cihazın ağından: süre, ağın dönüp dönmediği ve kaçıncı yeniden bağlanma olduğu.</summary>
    public static string DropLine(long seconds, bool offline, int attempt) =>
        $"{ConsoleLine(seconds, offline)}; sessiz yeniden bağlanma hakkından düşülmedi ({attempt}/{MaxRetries})";

    /// <summary>PS5/PS4 kopması cihazın ağından (yeniden deneme kuralı değişmez, yalnız ekrandaki neden).</summary>
    public static string ConsoleLine(long seconds, bool offline) =>
        $"bu cihazın ağı koptu ({seconds} sn{(offline ? ", henüz dönmedi" : "")}), kopma nedeni: cihazın ağı";

    public static string ReturnedLine(long seconds) => $"bu cihazın ağı döndü ({seconds} sn sonra); yeniden bağlanılıyor";

    public static readonly string LimitLine =
        $"bu cihazın ağı {RetryWindowMs / 60_000} dk içinde {MaxRetries} kezden çok koptu: yeniden denenmiyor, yayın durdu";

    public static readonly string WaitLimitLine = $"bu cihazın ağı {MaxWaitMs / 60_000} dk içinde dönmedi: yeniden denenmiyor, yayın durdu";
}

/// <summary>
/// Sürecin ağ durumu. <see cref="LgTv.SenderAddressWatcher"/> çalıştığı sürece besler (ayrı bir ağ dinleyicisi yoktur);
/// izleyici yoksa (Linux paneli) ağ hep var sayılır. Konsol oturumu karar verirken ve beklerken adreslere kendisi de yeniden
/// baktırır: sistemin ağ bildirimi kopmadan birkaç saniye sonra gelebiliyor.
/// </summary>
/// <param name="clock">Milisaniye saati (testlerde sahte saat); verilmezse <see cref="Environment.TickCount64"/>.</param>
public sealed class DeviceNetwork(Func<long>? clock = null)
{
    public static DeviceNetwork Shared { get; } = new();

    /// <param name="Seconds">Kesintinin süresi.</param>
    /// <param name="Offline">Ağ hâlâ yok.</param>
    public readonly record struct DropCause(long Seconds, bool Offline);

    private readonly Func<long> clock = clock ?? (() => Environment.TickCount64);
    private readonly object gate = new();
    private DeviceNetworkState state = new();
    private object? owner;
    private Func<IReadOnlyList<string>>? read;

    /// <summary>İzleyici başladı: ağ durumu onun okuduğu adreslerden bilinir.</summary>
    internal void Attach(object watcher, Func<IReadOnlyList<string>> read)
    {
        lock (gate)
        {
            owner = watcher;
            this.read = read;
            state = new();
        }
        Refresh();
    }

    /// <summary>İzleyici durdu (yerine yenisi geçtiyse yenisine dokunulmaz).</summary>
    internal void Detach(object watcher)
    {
        lock (gate)
        {
            if (!ReferenceEquals(owner, watcher)) return;
            owner = null;
            read = null;
            state = new();
        }
    }

    /// <summary>Adreslere yeniden bakar.</summary>
    public void Refresh()
    {
        object? watched;
        Func<IReadOnlyList<string>>? current;
        lock (gate) (watched, current) = (owner, read);
        if (watched is null || current is null) return;
        // Kendi kendine verilen adres (169.254.x) ağ değildir: DHCP yanıtı gelmeyince Windows bunu verir.
        var online = current().Any(address => !address.StartsWith("169.254.", StringComparison.Ordinal));
        lock (gate) if (ReferenceEquals(owner, watched)) state.Update(online, clock());
    }

    /// <summary>Bu kopma cihazın kendi ağından mı (bkz. <see cref="DeviceNetworkState.Cause"/>).</summary>
    public DropCause? Cause(long? lastFrameMs, long attemptMs)
    {
        Refresh();
        lock (gate) return state.Cause(lastFrameMs, attemptMs) is { } last ? new DropCause(last.Seconds(clock()), last.ReturnedMs is null) : null;
    }

    public DeviceNetworkState.RetryStep NextRetryStep(long waitingSinceMs)
    {
        Refresh();
        lock (gate) return state.NextRetryStep(waitingSinceMs, clock());
    }

    public bool IsOffline { get { lock (gate) return state.IsOffline; } }

    /// <summary>Son kesintinin süresi (sn).</summary>
    public long LastOutageSeconds { get { lock (gate) return state.Outage?.Seconds(clock()) ?? 0; } }

    public long NowMs => clock();
}

/// <summary>
/// PS5/PS4 oturumunun son kopması bu cihazın ağından mı. Yeniden deneme kuralı değişmez (PS5 oturumu ağ kopmasında zaten 15 dk
/// boyunca dener); yalnız ekranda ve TV notunda "PS5'e ulaşılamıyor" yerine doğru neden yazar.
/// </summary>
public sealed class DeviceNetworkDrop(DeviceNetwork? network = null)
{
    /// <summary>Görüntü bekçisi oturumu en geç bu kadar kare boşluğundan sonra kapatır (<c>PictureWatchdog.StallAfter</c>):
    /// akış sürerken kopan bağlantının son karesi bundan eski değildir.</summary>
    public const long PictureStallMs = 15_000;

    public enum Event
    {
        Connecting, Streaming,
        /// <summary>Nedeni ağ olabilecek kopma: PS5 bulunamadı, bağlantı koptu, görüntü durdu, denemeler tutmadı.</summary>
        NetworkDrop,
        /// <summary>Nedeni PS5'in söylediği kopma (reddetti, kapattı, şifre istedi…).</summary>
        OtherDisconnect,
    }

    private readonly DeviceNetwork network = network ?? DeviceNetwork.Shared;
    private long attemptMs;
    private bool wasStreaming;

    /// <summary>Son kopma bu cihazın ağından.</summary>
    public bool Active { get; private set; }

    public void Reset()
    {
        Active = false;
        attemptMs = 0;
        wasStreaming = false;
    }

    /// <returns>Yeni kopma cihazın ağındansa günlüğe yazılacak satır (aynı kesintinin sonraki denemelerinde null).</returns>
    public string? Note(Event value)
    {
        switch (value)
        {
            case Event.Connecting:
                attemptMs = network.NowMs;
                wasStreaming = false;
                break;
            case Event.Streaming:
                wasStreaming = true;
                Active = false;
                break;
            case Event.OtherDisconnect:
                wasStreaming = false;
                Active = false;
                break;
            case Event.NetworkDrop:
                var cause = network.Cause(wasStreaming ? network.NowMs - PictureStallMs : null, attemptMs);
                var known = Active;
                wasStreaming = false;
                Active = cause is not null;
                if (cause is { } found && !known) return DeviceNetworkState.ConsoleLine(found.Seconds, found.Offline);
                break;
        }
        return null;
    }
}

/// <summary>
/// Konsol bağlantısı bu bilgisayarın kendi ağı yüzünden koptuğunda gösterilen metinler: konsol suçlanmaz (Mac
/// <c>DeviceNetworkText</c>, telefonlarda aynı metnin Wi-Fi'lı hâli).
/// </summary>
public static class DeviceNetworkText
{
    public const string Lost = "This computer lost its network connection. It will reconnect on its own when the connection is back.";
    public const string Stopped = "This computer's network connection keeps dropping or isn't coming back. On Wi-Fi, move closer to the router or use its 5 GHz network; on a cable, check the cable. If that doesn't help, restart the router and the computer, then press Reconnect.";
}
