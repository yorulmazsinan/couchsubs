// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Samsung'da geliştirici bağlantısı (sdb) TV uygulamasını açamayınca 8002 uzaktan kumanda bağlantısına geçilsin mi.
///
/// #1862 (CS-YRXPWZ, Android beta.135, Samsung NU7300 Tizen 4.0): Wi-Fi 10 sn kadar gidip geldi; TV yeniden izin sordu ve
/// çalışan TV uygulaması baştan başladı. Bekçi sdb portuna o an ulaşamayınca hemen 8002'ye geçiyordu (günlüğe yazılmıyordu; neden
/// koddan ve olayların zamanından çıkarıldı): TV, uygulama kendiliğinden geri bağlansa da izin soruyor, izin verilince gelen açma
/// komutu çalışan uygulamayı baştan başlatıyordu. Artık:
/// - TV uygulaması (ya da eşleşme bekleyen TV) bağlıysa 8002 hiç açılmaz; TV izin verdikten sonra da yeniden bakılır.
/// - Arka plandaki bekçi, daha önce sdb ile açılmış TV'de sdb'ye yalnız ulaşılamadıysa 8002'ye geçmez, sonraki denemeyi
///   bekler (sdb izin sormaz; TV adres değiştirdiyse yine ağda aranır). Arka arkaya `maxWaits` denemede de ulaşılamadıysa
///   kesinti değil, sdb artık çalışmıyor olabilir (Host PC IP değişti, geliştirici modu kapandı): 8002'ye geçilir.
/// - Çeviri başlarken, "Otomatik açmayı dene"de, sdb'nin hiç çalışmadığı TV'de (geliştirici modu kapalı, Host PC IP başka
///   cihaz) ve TV sdb'de yanıt verip açmadığında 8002 eskisi gibi kullanılır.
/// Windows ve Android'deki SamsungRemoteRule ile aynı; ortak deneme dosyası Fixtures/samsung-remote-rule.json.
public enum SamsungRemoteRule {
    public enum Step: String, Equatable, Sendable {
        /// TV uygulaması bağlı: hiçbir bağlantı açılmaz, komut gitmez.
        case connected
        /// Bu TV sdb ile açılıyor, sdb'ye yalnız o an ulaşılamadı: 8002 denenmez, bekçinin sonraki denemesi beklenir.
        case wait
        /// Uzaktan kumanda bağlantısıyla (8002) açılır; saklı izin yoksa TV izin sorar.
        case remote
    }

    /// Arka plandaki bekçinin 8002'ye geçmeden arka arkaya en çok bu kadar denemesi bekler (30 sn, sonra 1 dk).
    public static let maxWaits = 2

    /// `asked`: açma istendi (`SamsungOpenAsk`); `sdb`: sdb denemesinin sonucu; `sdbKnown`: bu adresteki TV'de sdb daha önce
    /// çalıştı; `waits`: arka arkaya beklenen deneme sayısı.
    public static func step(connected: Bool, asked: Bool, sdb: SamsungSdbOpen, sdbKnown: Bool, waits: Int = 0) -> Step {
        if connected { return .connected }
        return !asked && sdbKnown && sdb == .unreachable && waits < maxWaits ? .wait : .remote
    }

    // tvinstall.log satırları (dört platformda aynı metin). Jeton ve sertifika yazılmaz; yalnız saklı izin var mı denir.

    public static func remoteLine(host: String, sdb: SamsungSdbOpen, hasPermission: Bool) -> String {
        "Samsung \(host): "
            + (sdb == .unreachable ? "geliştirici bağlantısına (sdb) ulaşılamadı" : "geliştirici bağlantısı (sdb) uygulamayı açamadı")
            + "; uzaktan kumanda yolu (8002) deneniyor, "
            + (hasPermission ? "saklı izin var" : "saklı izin yok: TV'de izin penceresi çıkabilir")
    }

    public static func waitLine(host: String) -> String {
        "Samsung \(host): geliştirici bağlantısına (sdb) o an ulaşılamadı; bu TV sdb ile açılıyor, uzaktan kumanda yolu (8002) denenmedi, sonraki deneme beklenecek"
    }

    public static func connectedLine(host: String) -> String {
        "Samsung \(host): TV uygulaması bu arada bağlandı; uzaktan kumanda yolu (8002) açılmadı"
    }

    public static func notSentLine(host: String) -> String {
        "Samsung \(host): 8002 bağlantısı kuruldu ama TV uygulaması bu arada bağlandı; açma komutu gönderilmedi"
    }

    public static func sentLine(host: String) -> String { "Samsung \(host): açma komutu 8002'den gönderildi" }

    public static func noConnectionLine(host: String) -> String {
        "Samsung \(host): 8002 bağlantısı kurulamadı ya da TV'deki izin onaylanmadı; açma komutu gönderilmedi"
    }
}

/// TV uygulamasının açılması istendi mi: çeviri başladı ve uygulama henüz bağlanmadı ya da kullanıcı "Otomatik açmayı dene"
/// dedi. TV uygulaması bağlanınca istek yerine gelmiş sayılır; sonraki denemeler bekçinin kendi denemesidir ve TV'de izin
/// penceresi çıkarmaz (`SamsungRemoteRule`). Windows ve Android'deki SamsungOpenAsk ile aynı.
public final class SamsungOpenAsk: @unchecked Sendable {
    private let lock = NSLock()
    private var pending = true
    private var waited = 0

    public init() {}

    public var asked: Bool { lock.withLock { pending } }
    /// 8002 denenmeden arka arkaya beklenen deneme sayısı.
    public var waits: Int { lock.withLock { waited } }

    /// Kullanıcı açılmasını istedi.
    public func request() { lock.withLock { pending = true; waited = 0 } }

    /// TV uygulaması bağlandı.
    public func connected() { lock.withLock { pending = false; waited = 0 } }

    /// sdb'ye ulaşılamadı, 8002 denenmedi.
    public func noteWait() { lock.withLock { waited += 1 } }
}

/// Bekçinin bu denemesinde sdb'ye ulaşılamadı ve 8002 bilerek denenmedi (`SamsungRemoteRule.Step.wait`).
public struct SamsungOpenWaiting: Error {}
