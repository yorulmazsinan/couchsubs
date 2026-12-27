// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core.LgTv;

/// <summary>Samsung'da sdb açamayınca ne yapılacağı (<see cref="SamsungRemoteRule"/>).</summary>
public enum SamsungRemoteStep
{
    /// <summary>TV uygulaması bağlı: hiçbir bağlantı açılmaz, komut gitmez.</summary>
    Connected,
    /// <summary>Bu TV sdb ile açılıyor, sdb'ye yalnız o an ulaşılamadı: 8002 denenmez, bekçinin sonraki denemesi beklenir.</summary>
    Wait,
    /// <summary>Uzaktan kumanda bağlantısıyla (8002) açılır; saklı izin yoksa TV izin sorar.</summary>
    Remote,
}

/// <summary>
/// Samsung'da geliştirici bağlantısı (sdb) TV uygulamasını açamayınca 8002 uzaktan kumanda bağlantısına geçilsin mi.
/// <para>
/// #1862 (CS-YRXPWZ, Android beta.135, Samsung NU7300 Tizen 4.0): Wi-Fi 10 sn kadar gidip geldi; TV yeniden izin sordu ve
/// çalışan TV uygulaması baştan başladı. Bekçi sdb portuna o an ulaşamayınca hemen 8002'ye geçiyordu (günlüğe yazılmıyordu; neden
/// koddan ve olayların zamanından çıkarıldı): TV, uygulama kendiliğinden geri bağlansa da izin soruyor, izin verilince gelen açma
/// komutu çalışan uygulamayı baştan başlatıyordu. Artık:
/// </para>
/// <para>
/// TV uygulaması (ya da eşleşme bekleyen TV) bağlıysa 8002 hiç açılmaz; TV izin verdikten sonra da yeniden bakılır.
/// Arka plandaki bekçi, daha önce sdb ile açılmış TV'de sdb'ye yalnız ulaşılamadıysa 8002'ye geçmez, sonraki denemeyi bekler
/// (sdb izin sormaz; TV adres değiştirdiyse yine ağda aranır). Arka arkaya <see cref="MaxWaits"/> denemede de ulaşılamadıysa
/// kesinti değil, sdb artık çalışmıyor olabilir (Host PC IP değişti, geliştirici modu kapandı): 8002'ye geçilir. Çeviri
/// başlarken, "Otomatik açmayı dene"de, sdb'nin hiç çalışmadığı TV'de (geliştirici modu kapalı, Host PC IP başka cihaz) ve TV
/// sdb'de yanıt verip açmadığında 8002 eskisi gibi kullanılır.
/// </para>
/// Mac/iPhone ve Android'deki SamsungRemoteRule ile aynı; ortak deneme dosyası samsung-remote-rule.json.
/// </summary>
public static class SamsungRemoteRule
{
    /// <summary>Arka plandaki bekçinin 8002'ye geçmeden arka arkaya en çok bu kadar denemesi bekler (30 sn, sonra 1 dk).</summary>
    public const int MaxWaits = 2;

    /// <param name="asked">Açma istendi (<see cref="SamsungOpenAsk"/>).</param>
    /// <param name="sdb">sdb denemesinin sonucu.</param>
    /// <param name="sdbKnown">Bu adresteki TV'de sdb daha önce çalıştı.</param>
    /// <param name="waits">Arka arkaya beklenen deneme sayısı.</param>
    public static SamsungRemoteStep Step(bool connected, bool asked, SamsungSdbOpen sdb, bool sdbKnown, int waits = 0) =>
        connected ? SamsungRemoteStep.Connected
        : !asked && sdbKnown && sdb == SamsungSdbOpen.Unreachable && waits < MaxWaits ? SamsungRemoteStep.Wait
        : SamsungRemoteStep.Remote;

    // tvinstall.log satırları (dört platformda aynı metin). Jeton ve sertifika yazılmaz; yalnız saklı izin var mı denir.

    public static string RemoteLine(string host, SamsungSdbOpen sdb, bool hasPermission) =>
        $"Samsung {host}: "
        + (sdb == SamsungSdbOpen.Unreachable ? "geliştirici bağlantısına (sdb) ulaşılamadı" : "geliştirici bağlantısı (sdb) uygulamayı açamadı")
        + "; uzaktan kumanda yolu (8002) deneniyor, "
        + (hasPermission ? "saklı izin var" : "saklı izin yok: TV'de izin penceresi çıkabilir");

    public static string WaitLine(string host) =>
        $"Samsung {host}: geliştirici bağlantısına (sdb) o an ulaşılamadı; bu TV sdb ile açılıyor, uzaktan kumanda yolu (8002) denenmedi, sonraki deneme beklenecek";

    public static string ConnectedLine(string host) =>
        $"Samsung {host}: TV uygulaması bu arada bağlandı; uzaktan kumanda yolu (8002) açılmadı";

    public static string NotSentLine(string host) =>
        $"Samsung {host}: 8002 bağlantısı kuruldu ama TV uygulaması bu arada bağlandı; açma komutu gönderilmedi";

    public static string SentLine(string host) => $"Samsung {host}: açma komutu 8002'den gönderildi";

    public static string NoConnectionLine(string host) =>
        $"Samsung {host}: 8002 bağlantısı kurulamadı ya da TV'deki izin onaylanmadı; açma komutu gönderilmedi";
}

/// <summary>
/// TV uygulamasının açılması istendi mi: çeviri başladı ve uygulama henüz bağlanmadı ya da kullanıcı "Otomatik açmayı dene"
/// dedi. TV uygulaması bağlanınca istek yerine gelmiş sayılır; sonraki denemeler bekçinin kendi denemesidir ve TV'de izin
/// penceresi çıkarmaz (<see cref="SamsungRemoteRule"/>). Mac/iPhone ve Android'deki SamsungOpenAsk ile aynı.
/// </summary>
public sealed class SamsungOpenAsk
{
    private readonly object gate = new();
    private bool asked = true;
    private int waits;

    public bool Asked { get { lock (gate) return asked; } }

    /// <summary>8002 denenmeden arka arkaya beklenen deneme sayısı.</summary>
    public int Waits { get { lock (gate) return waits; } }

    /// <summary>Kullanıcı açılmasını istedi.</summary>
    public void Request() { lock (gate) { asked = true; waits = 0; } }

    /// <summary>TV uygulaması bağlandı.</summary>
    public void Connected() { lock (gate) { asked = false; waits = 0; } }

    /// <summary>sdb'ye ulaşılamadı, 8002 denenmedi.</summary>
    public void Waited() { lock (gate) waits++; }
}

/// <summary>Bekçinin bu denemesinde sdb'ye ulaşılamadı ve 8002 bilerek denenmedi (<see cref="SamsungRemoteStep.Wait"/>).</summary>
public sealed class SamsungOpenWaitingException() : Exception("sdb'ye ulaşılamadı, sonraki deneme bekleniyor");
