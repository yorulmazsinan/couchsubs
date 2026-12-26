// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;

namespace CouchSubs.Shell;

/// <summary>
/// Xbox karesinin okunmadan önce küçültüldüğü genişlik (#1958). #1314'ten beri kare hep 1280 genişliğe ve 0,8 kaliteli
/// JPEG'e iniyordu; Windows yazı tanıması altyazıların %48'ini hatasız okudu. Aynı satırlar 0,92 kaliteyle 1280'de %53,
/// 1600'de %69, 1920'de %73 (biçim başına 585 okuma: 53 gerçek kare ve 1440p sentetik satırlar). Mac/iPhone 1920×1080 okur.
/// Kare büyüyünce kodlama, çözme ve okuma uzar; bu yüzden bağlantı 1280'de başlar ve ölçüme göre basamak basamak büyür:
/// <list type="bullet">
/// <item>Sayfanın 10 sn'lik özetinde (<see cref="Window"/>) kare hattı bir üst basamağa sığacaksa büyür: kare başına iş
/// (kodlama + çözme) piksel sayısıyla büyütülünce <see cref="RiseWorkMs"/>'yi aşmıyor, işlemci ve okuma kareleri
/// seyreltmemiş (<see cref="Core.FrameCadence"/>), kare onayları gecikmemiş.</item>
/// <item>Kare başına iş <see cref="DropWorkMs"/>'yi ya da kare aralığı <see cref="DropIntervalMs"/>'yi aşarsa bir basamak iner.</item>
/// <item>Kare onayı 250 ms'den uzun gecikirse doğrudan 1280'e iner: Xbox onay alamayınca görüntü kanalını kapatıyor (#1314).
/// Büyük karede bağlantı koparsa da 1280'den başlanır.</item>
/// </list>
/// İnince <see cref="FirstHoldMs"/> boyunca büyümez; inişler sürerse bekleme ikiye katlanır (gidip gelmesin). JPEG'i sayfanın
/// ana iş parçacığı kodluyorsa (Worker yok) hep 1280: eski kopmaların nedeni buydu. Sayfa aynı üst sınırı kendisi de uygular.
/// Arayüz iş parçacığında çağrılır.
/// </summary>
public sealed class XboxFrameWidth
{
    /// <summary>Basamaklar; ilki başlangıç ve güvenli boy (player.html BASE_FRAME_WIDTH).</summary>
    public static readonly IReadOnlyList<int> Steps = [1280, 1600, 1920];

    /// <summary>Üst basamakta beklenen kare işi en çok bu kadar: kare aralığı (100 ms) dolmasın.</summary>
    public const double RiseWorkMs = 70;
    public const double DropWorkMs = 100;
    /// <summary>Okuma ve işlemci kare aralığını bu kadar açtıysa (<see cref="Core.FrameCadence.BusyIntervalMs"/>) büyümez.</summary>
    public const double RiseIntervalMs = Core.FrameCadence.BusyIntervalMs;
    /// <summary>Kare aralığı bu kadar açıldıysa (<see cref="Core.FrameCadence.FullIntervalMs"/>) iner.</summary>
    public const double DropIntervalMs = Core.FrameCadence.FullIntervalMs;
    /// <summary>Özette bundan az kare varsa (görüntü değişmiyor) ölçüm sayılmaz.</summary>
    public const int MinFrames = 20;
    public const long FirstHoldMs = 60_000;
    public const long MaxHoldMs = 16 * 60_000;
    /// <summary>Büyüdükten sonra bu kadar sorunsuz sürdüyse bekleme süresi başa döner.</summary>
    public const long SettledMs = 5 * 60_000;

    /// <summary>10 sn'lik ölçüm: kare sayısı, kare başına ortalama kodlama ve çözme süresi, istenen kare aralığının ortalaması,
    /// 250 ms'yi aşan kare onayı aralığı sayısı, JPEG'i Worker mı kodluyor.</summary>
    public readonly record struct Window(int Frames, double EncodeMs, double DecodeMs, double IntervalMs, int LateAcks, bool Worker);

    private int step;
    private long? heldUntil;
    private long hold = FirstHoldMs;
    private long changedAt;

    /// <summary>Sayfanın kareyi en çok indireceği genişlik.</summary>
    public int Width => Steps[step];

    /// <summary>Yeni WebRTC bağlantısı: 1280'den başlar. Önceki bağlantı daha büyük karede koptuysa hemen büyümez.</summary>
    public void Connected(long nowMs)
    {
        if (step > 0) Lower(0, nowMs);
        changedAt = nowMs;
    }

    /// <summary>10 sn'lik ölçümden sonra genişlik değiştiyse günlük satırı, değişmediyse null.</summary>
    public string? Report(Window window, long nowMs)
    {
        var from = Width;
        // Ana iş parçacığında kodlanıyor: kare ne kadar küçükse o kadar iyi.
        if (!window.Worker) return step == 0 ? null : Changed(from, Lowered(0, nowMs), "kodlama ana iş parçacığında", window);
        if (window.LateAcks > 0)
            return step == 0 ? null : Changed(from, Lowered(0, nowMs), "kare onayı gecikti", window);
        if (window.Frames < MinFrames) return null;
        var work = window.EncodeMs + window.DecodeMs;
        if (step > 0 && (work > DropWorkMs || window.IntervalMs >= DropIntervalMs))
            return Changed(from, Lowered(step - 1, nowMs), work > DropWorkMs ? "kare hattı yavaş" : "işlemci dolu ya da okuma yavaş", window);
        if (step > 0 && nowMs - changedAt >= SettledMs) hold = FirstHoldMs;
        if (step == Steps.Count - 1 || heldUntil is { } until && nowMs < until || window.IntervalMs >= RiseIntervalMs) return null;
        double next = Steps[step + 1], current = Steps[step];
        if (work * (next * next) / (current * current) > RiseWorkMs) return null;
        step++;
        changedAt = nowMs;
        heldUntil = null;
        return Changed(from, Width, "kare hattı yetişiyor", window);
    }

    private int Lowered(int target, long nowMs)
    {
        Lower(target, nowMs);
        return Width;
    }

    private void Lower(int target, long nowMs)
    {
        step = target;
        changedAt = nowMs;
        heldUntil = nowMs + hold;
        hold = Math.Min(MaxHoldMs, hold * 2);
    }

    private static string Changed(int from, int to, string why, Window window) => string.Create(CultureInfo.InvariantCulture,
        $"kare genişliği {from} → {to} ({why}: kodlama ort {window.EncodeMs:0.0} ms, çözme ort {window.DecodeMs:0.0} ms, " +
        $"kare aralığı {window.IntervalMs:0} ms, 250 ms'yi aşan onay {window.LateAcks})");
}
