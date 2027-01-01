// SPDX-License-Identifier: AGPL-3.0-only
// PS5'in oturum ortasında birden tamamen susması (#1862) ve buna karşı ağa yapılan duyuru. Kurallar Mac/iPhone'daki
// CouchSubsCore/ConsoleSilence.swift ve Android'deki core/ConsoleSilence.kt ile aynı; ortak deneme dosyası console-silence.json.

using System.Globalization;

namespace CouchSubs.Core;

/// <summary>
/// Oturum sürerken PS5'ten hiçbir paket gelmiyor mu, ağa ne zaman duyuru yapılacak ve günlüğe ne yazılacak.
///
/// #1862 (CS-BZBF6X, CS-HFK9J6): sorunsuz ~20 dakikadan sonra PS5'ten görüntü, UDP alındısı ve TCP'deki 5 sn'lik nabız aynı
/// anda kesiliyor; 15 sn sonra görüntü bekçisi oturumu kapatıyor ve PS5 ancak ağ taramasına yanıt veriyor. Aday neden:
/// konsolun sistemi (FreeBSD) bir cihazın MAC adresini 20 dakika saklar, süresi dolunca onu ağa yayınla (ARP) yeniden sorar.
/// Cihazın Wi-Fi'ı o yayınları kaçırırsa konsol ona hiçbir şey gönderemez; cihazın paketleri konsola ulaştığı için bu tarafta
/// bir sorun görünmez. Bu cihazın ağa yaptığı herhangi bir ARP yayını konsoldaki kaydı yeniler (FreeBSD <c>in_arpinput</c>:
/// soran cihazın kaydı varsa, başkası sorulsa da güncellenir). Yayını çekirdek, boş bir komşu adrese paket gönderilince
/// kendisi yapar (<see cref="NetworkNotice"/>).
///
/// Duyuru oturum sürerken birkaç dakikada bir, konsol susunca hemen ve birkaç kez daha yapılır. Görüntü bekçisi ve yeniden
/// bağlanma değişmez: konsol dönmezse oturum eskisi gibi 15. saniyede yeniden kurulur.
/// </summary>
public sealed class ConsoleSilence
{
    /// <summary>Bu süredir hiçbir paket gelmiyorsa konsol susmuş sayılır. Görüntü saniyede 30-60 kare gelir; nabız 5 sn'de bir.</summary>
    public const long SilentMs = 2000;
    /// <summary>Konsol sustuktan sonra duyuruların anları (son paketten beri). Sonuncusu bekçinin 15 sn'sinden öncedir.</summary>
    public static readonly IReadOnlyList<long> RecoverySteps = [2000, 4000, 7000, 11_000];
    /// <summary>Oturum bağlandıktan sonraki ilk duyuru: konsoldaki kayıt oturumdan önce alınmış, süresi dolmak üzere olabilir.</summary>
    public const long FirstNoticeMs = 5000;
    /// <summary>Oturum sürerken duyuru aralığı; konsolun 20 dakikasının çok altında, bir ikisi yolda kaybolsa da yeter.</summary>
    public const long NoticeEveryMs = 240_000;
    /// <summary>Konsoldan paket geldiği hâlde bu süredir görüntü yoksa günlüğe yazılır (eski paket hatası bu türdendi, CS-DY6UMK).</summary>
    public const long PictureLostMs = 5000;
    /// <summary>Nabız (5 sn'de bir) bu süredir gelmediyse sürmüyor sayılır.</summary>
    public const long HeartbeatLostMs = 12_000;
    /// <summary>Bakma aralığı; konsol susmuşken sıklaşır, böylece dönüş anı günlükte ~0,2 sn doğrulukla yazılır.</summary>
    public const int PollMs = 500;
    public const int SilentPollMs = 200;

    /// <summary>Son olaylardan beri geçen süreler (ms); null: hiç olmadı ya da bilinmiyor.</summary>
    /// <param name="ReceivedMs">Konsoldan gelen son paket (UDP ya da denetim bağlantısı, hangisi yeniyse).</param>
    /// <param name="PictureMs">Çözülen son görüntü; bu oturumda henüz görüntü gelmediyse null.</param>
    public readonly record struct Ages(long? ReceivedMs, long? HeartbeatMs, long? PictureMs);

    /// <summary>Oturumun bağlandığı an; bağlı değilken null.</summary>
    private long? connectedAt;
    /// <summary>Sıradaki düzenli duyuru.</summary>
    private long nextNotice;
    /// <summary>Bu oturumda yapılabilen son duyuru.</summary>
    private long? lastNotice;
    /// <summary>Düzenli duyurunun günlüğe yazılan son sonucu ("" yapıldı, yoksa nedeni); aynı sonuç yinelenmez.</summary>
    private string? reported;
    /// <summary>Konsol susmuşken gelen son paketin anı; susmamışken null.</summary>
    private long? silentSince;
    /// <summary>Bu sessizlikte sıradaki duyuru adımı, yapılabilen duyuru sayısı ve sonuncusunun anı.</summary>
    private int step;
    private int notices;
    private long? noticeAt;
    /// <summary>Konsol sessizlikten döndüğünde: görüntü hemen gelmez (anahtar kare beklenir), süre buradan sayılır.</summary>
    private long? returnedAt;
    /// <summary>Görüntü kesik, konsol konuşuyorken gelen son görüntünün anı.</summary>
    private long? pictureLostSince;

    /// <summary>Bir sonraki bakışa kadar beklenecek süre (ms).</summary>
    public int NextPollMs => silentSince is null ? PollMs : SilentPollMs;

    /// <summary>Oturum bağlandı.</summary>
    public void Connected(long nowMs)
    {
        Reset();
        connectedAt = nowMs;
        nextNotice = nowMs + FirstNoticeMs;
    }

    /// <summary>Oturum sürerken düzenli bakış. <paramref name="notice"/>: ağa duyuru yapar; yapılamadıysa nedeni, yapıldıysa
    /// null. Dönen satırlar günlüğe yazılır.</summary>
    public IReadOnlyList<string> Tick(long nowMs, Ages ages, Func<string?> notice)
    {
        if (connectedAt is not { } began) return [];
        if (ages.ReceivedMs is { } quiet && quiet >= SilentMs) return Silent(nowMs, quiet, ages, began, notice);
        var lines = new List<string>();
        if (silentSince is { } since && ages.ReceivedMs is { } received)
        {
            lines.Add(ReturnedLine(nowMs - received, since));
            silentSince = null;
            returnedAt = nowMs;
        }
        if (Picture(nowMs, ages, began) is { } picture) lines.Add(picture);
        if (nowMs >= nextNotice)
        {
            var failure = notice();
            Noted(nowMs, failure);
            if (reported != (failure ?? ""))
            {
                reported = failure ?? "";
                lines.Add(failure is null
                    ? Line($"PS5 için ağa duyuru: oturum sürerken {NoticeEveryMs / 60_000} dakikada bir")
                    : $"PS5 için ağa duyuru yapılamıyor: {failure}");
            }
        }
        return lines;
    }

    /// <summary>Oturum kapandı (bekçi, PS5 ya da kullanıcı). Konsol o sırada susmuşsa günlük satırı.</summary>
    public string? Ended(long nowMs)
    {
        var line = connectedAt is not null && silentSince is { } since
            ? Line($"PS5 sessizken oturum kapandı: {nowMs - since} ms'dir paket gelmiyordu ({notices} duyuru yanıtsız)")
            : null;
        Reset();
        return line;
    }

    private void Reset()
    {
        connectedAt = lastNotice = silentSince = noticeAt = returnedAt = pictureLostSince = null;
        nextNotice = 0;
        reported = null;
        step = notices = 0;
    }

    private IReadOnlyList<string> Silent(long nowMs, long received, Ages ages, long began, Func<string?> notice)
    {
        var begins = silentSince is null;
        if (begins)
        {
            silentSince = nowMs - received;
            step = notices = 0;
            noticeAt = null;
        }
        if (step >= RecoverySteps.Count || received < RecoverySteps[step]) return [];
        // Bakış geciktiyse (kuyruk meşguldü) kaçan adımlar art arda yapılmaz.
        while (step < RecoverySteps.Count && received >= RecoverySteps[step]) step++;
        var before = lastNotice is { } last ? Line($"önceki duyuru {(nowMs - last) / 1000} sn önce") : "önceki duyuru yok";
        var failure = notice();
        Noted(nowMs, failure);
        if (failure is null)
        {
            notices++;
            noticeAt = nowMs;
        }
        if (!begins) return [];
        return
        [
            Line($"PS5 sustu: görüntü ve nabız birlikte kesildi (son paket {received} ms önce, {Heartbeat(ages)}); ")
            + Line($"oturumun {Second(nowMs - received, began)}. saniyesi; {before}; ")
            + (failure is null ? "ağa duyuru yapıldı" : $"ağa duyuru yapılamadı: {failure}"),
        ];
    }

    private void Noted(long nowMs, string? failure)
    {
        nextNotice = nowMs + NoticeEveryMs;
        if (failure is null) lastNotice = nowMs;
    }

    private string ReturnedLine(long back, long since) =>
        Line($"PS5 {Math.Max(0, back - since)} ms sonra döndü (")
        + (noticeAt is { } sent ? Line($"duyurudan {Math.Max(0, back - sent)} ms sonra, {notices} duyuru") : "duyuru yapılamamıştı") + ")";

    /// <summary>Görüntünün konsol konuşurken kesilmesi ve dönmesi.</summary>
    private string? Picture(long nowMs, Ages ages, long began)
    {
        if (ages.ReceivedMs is not { } received || ages.PictureMs is not { } picture) return null;
        if (pictureLostSince is { } since)
        {
            if (picture >= PictureLostMs) return null;
            pictureLostSince = null;
            return Line($"Görüntü {Math.Max(0, nowMs - picture - since)} ms sonra döndü");
        }
        if (Math.Min(picture, returnedAt is { } back ? nowMs - back : picture) < PictureLostMs) return null;
        pictureLostSince = nowMs - picture;
        return (ages.HeartbeatMs is < HeartbeatLostMs
                   ? "Görüntü kesildi, PS5'in nabzı sürüyor"
                   : "Görüntü kesildi, PS5'ten paket geliyor ama nabız yok")
               + Line($" (son görüntü {picture} ms, son paket {received} ms önce, {Heartbeat(ages)}); ")
               + Line($"oturumun {Second(nowMs - picture, began)}. saniyesi");
    }

    private static string Heartbeat(Ages ages) =>
        ages.HeartbeatMs is { } ms ? Line($"son nabız {ms} ms önce") : "nabız hiç gelmedi";

    private static long Second(long at, long began) => Math.Max(0, at - began) / 1000;

    private static string Line(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Ağa duyuru: bu cihazın çekirdeğine bir ARP yayını yaptırmak ("şu adres kimde, bana söyleyin"). Yayın, MAC adresi bilinmeyen
/// bir komşu adrese paket gönderilince çıkar; yönetici yetkisi, yayın (broadcast) ya da çoklu yayın izni gerekmez, paketin
/// kendisi kimseye ulaşmaz. Adresler burada seçilir; gönderen kod ince ve platforma özgüdür (NetworkNoticeSender).
/// </summary>
public static class NetworkNotice
{
    /// <summary>Bir duyuruda kaç adrese gönderilir: Wi-Fi yayınları alındısızdır, biri kaybolabilir.</summary>
    public const int PerNotice = 2;
    /// <summary>"discard" kapısı: adres kullanımda çıkarsa bile hiçbir hizmete dokunulmaz.</summary>
    public const int Port = 9;
    /// <summary>Adresler alt ağın sonundan, en çok bu kadarlık bölümden seçilir.</summary>
    private const uint MaxSpan = 200;

    // Duyuru yapılamamasının nedeni; günlüğe yazılır (Mac/iPhone ve Android'de aynı).
    public const string UnknownAddress = "bu cihazın ağ adresi okunamadı";
    public const string NotHome = "ev ağı adresi değil";
    public const string PointToPoint = "VPN ya da noktadan noktaya bağlantı";
    public const string OtherSubnet = "PS5 başka bir alt ağda";
    public const string NoRoom = "alt ağda uygun adres yok";
    public const string SendFailed = "gönderilemedi";

    /// <summary>Seçilen adresler ya da (boşsa) duyuru yapılamamasının nedeni.</summary>
    public readonly record struct Choice(IReadOnlyList<string> Targets, string? Refusal);

    /// <summary>
    /// Duyurunun gönderileceği adresler. <paramref name="local"/> ve <paramref name="prefix"/>: bu cihazın konsola giden
    /// arayüzü. <paramref name="avoid"/>: TV gibi bilinen cihazlar. <paramref name="round"/> her duyuruda bir artar: her
    /// seferinde başka adresler seçilir (yanıt vermeyen adresi çekirdek bir süre sormaz).
    ///
    /// Modemler adresleri çoğunlukla baştan dağıttığı için alt ağın son dörtte birinden seçilir. Modemin alışılmış adresleri
    /// (.1, .254), ağ ve yayın adresleri (.0, .255), bu cihaz, konsol ve <paramref name="avoid"/> hiç seçilmez.
    /// </summary>
    public static Choice Select(string local, int prefix, bool pointToPoint, string console, IReadOnlyList<string> avoid, int round)
    {
        if (Parse(local) is not { } own || Parse(console) is not { } host) return Refused(UnknownAddress);
        if (!IsHome(own)) return Refused(NotHome);
        if (pointToPoint) return Refused(PointToPoint);
        if (prefix is < 8 or > 30) return Refused(NoRoom);
        var mask = uint.MaxValue << (32 - prefix);
        if ((own & mask) != (host & mask)) return Refused(OtherSubnet);
        var broadcast = own | ~mask;
        var hosts = ~mask - 1;
        var span = Math.Min(MaxSpan, Math.Max(hosts / 4, Math.Min(hosts, 8)));
        var taken = avoid.Select(Parse).OfType<uint>().Append(own).Append(host).ToHashSet();
        var free = Enumerable.Range(1, (int)span).Select(back => broadcast - (uint)back)
            .Where(address => !taken.Contains(address) && (address & 0xff) is >= 2 and <= 253).ToList();
        if (free.Count == 0) return Refused(NoRoom);
        return new(Enumerable.Range(0, Math.Min(PerNotice, free.Count)).Select(n => Text(free[(round * PerNotice + n) % free.Count])).ToList(), null);
    }

    private static Choice Refused(string reason) => new([], reason);

    private static uint? Parse(string address)
    {
        var parts = address.Split('.');
        if (parts.Length != 4) return null;
        uint value = 0;
        foreach (var part in parts)
        {
            if (!byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var octet)) return null;
            value = value << 8 | octet;
        }
        return value;
    }

    private static string Text(uint address) => $"{address >> 24}.{address >> 16 & 0xff}.{address >> 8 & 0xff}.{address & 0xff}";

    /// <summary>10.x, 172.16-31.x, 192.168.x.</summary>
    private static bool IsHome(uint address) => address >> 24 == 10 || address >> 20 == 0xac1 || address >> 16 == 0xc0a8;
}
