// SPDX-License-Identifier: AGPL-3.0-only
// PS5'in oturum ortasında birden tamamen susması (#1862) ve buna karşı ağa yapılan duyuru. Kurallar Windows'taki
// CouchSubs.Core/ConsoleSilence.cs ve Android'deki core/ConsoleSilence.kt ile aynı; ortak deneme dosyası
// Fixtures/console-silence.json.

import Foundation

/// Oturum sürerken PS5'ten hiçbir paket gelmiyor mu, ağa ne zaman duyuru yapılacak ve günlüğe ne yazılacak.
///
/// #1862 (CS-BZBF6X, CS-HFK9J6): sorunsuz ~20 dakikadan sonra PS5'ten görüntü, UDP alındısı ve TCP'deki 5 sn'lik nabız aynı
/// anda kesiliyor; 15 sn sonra görüntü bekçisi oturumu kapatıyor ve PS5 ancak ağ taramasına yanıt veriyor. Aday neden:
/// konsolun sistemi (FreeBSD) bir cihazın MAC adresini 20 dakika saklar, süresi dolunca onu ağa yayınla (ARP) yeniden sorar.
/// Telefonun Wi-Fi'ı o yayınları kaçırırsa konsol telefona hiçbir şey gönderemez; telefonun paketleri konsola ulaştığı için
/// telefon tarafında bir sorun görünmez. Bu cihazın ağa yaptığı herhangi bir ARP yayını konsoldaki kaydı yeniler (FreeBSD
/// `in_arpinput`: soran cihazın kaydı varsa, başkası sorulsa da güncellenir). Yayını çekirdek, boş bir komşu adrese paket
/// gönderilince kendisi yapar (`NetworkNotice`).
///
/// Duyuru oturum sürerken birkaç dakikada bir, konsol susunca hemen ve birkaç kez daha yapılır. Görüntü bekçisi ve yeniden
/// bağlanma değişmez: konsol dönmezse oturum eskisi gibi 15. saniyede yeniden kurulur.
public struct ConsoleSilence: Equatable, Sendable {
    /// Bu süredir hiçbir paket gelmiyorsa konsol susmuş sayılır. Görüntü saniyede 30-60 kare gelir; nabız 5 sn'de bir.
    public static let silentMs = 2000
    /// Konsol sustuktan sonra duyuruların anları (son paketten beri). Sonuncusu bekçinin 15 sn'sinden öncedir.
    public static let recoverySteps = [2000, 4000, 7000, 11_000]
    /// Oturum bağlandıktan sonraki ilk duyuru: konsoldaki kayıt oturumdan önce alınmış, süresi dolmak üzere olabilir.
    public static let firstNoticeMs = 5000
    /// Oturum sürerken duyuru aralığı; konsolun 20 dakikasının çok altında, bir ikisi yolda kaybolsa da yeter.
    public static let noticeEveryMs = 240_000
    /// Konsoldan paket geldiği hâlde bu süredir görüntü yoksa günlüğe yazılır (eski paket hatası bu türdendi, CS-DY6UMK).
    public static let pictureLostMs = 5000
    /// Nabız (5 sn'de bir) bu süredir gelmediyse sürmüyor sayılır.
    public static let heartbeatLostMs = 12_000
    /// Bakma aralığı; konsol susmuşken sıklaşır, böylece dönüş anı günlükte ~0,2 sn doğrulukla yazılır.
    public static let pollMs = 500
    public static let silentPollMs = 200

    /// Son olaylardan beri geçen süreler (ms); nil: hiç olmadı ya da bilinmiyor.
    public struct Ages: Equatable, Sendable {
        /// Konsoldan gelen son paket (UDP ya da denetim bağlantısı, hangisi yeniyse).
        public var receivedMs: Int?
        public var heartbeatMs: Int?
        /// Çözülen son görüntü; bu oturumda henüz görüntü gelmediyse nil.
        public var pictureMs: Int?

        public init(receivedMs: Int?, heartbeatMs: Int?, pictureMs: Int?) {
            self.receivedMs = receivedMs
            self.heartbeatMs = heartbeatMs
            self.pictureMs = pictureMs
        }
    }

    /// Oturumun bağlandığı an; bağlı değilken nil.
    private var connectedAt: Int?
    /// Sıradaki düzenli duyuru.
    private var nextNotice = 0
    /// Bu oturumda yapılabilen son duyuru.
    private var lastNotice: Int?
    /// Düzenli duyurunun günlüğe yazılan son sonucu ("" yapıldı, yoksa nedeni); aynı sonuç yinelenmez.
    private var reported: String?
    /// Konsol susmuşken gelen son paketin anı; susmamışken nil.
    private var silentSince: Int?
    /// Bu sessizlikte sıradaki duyuru adımı, yapılabilen duyuru sayısı ve sonuncusunun anı.
    private var step = 0
    private var notices = 0
    private var noticeAt: Int?
    /// Konsol sessizlikten döndüğünde: görüntü hemen gelmez (anahtar kare beklenir), süre buradan sayılır.
    private var returnedAt: Int?
    /// Görüntü kesik, konsol konuşuyorken gelen son görüntünün anı.
    private var pictureLostSince: Int?

    public init() {}

    /// Bir sonraki bakışa kadar beklenecek süre (ms).
    public var nextPollMs: Int { silentSince == nil ? Self.pollMs : Self.silentPollMs }

    /// Oturum bağlandı.
    public mutating func connected(atMs now: Int) {
        self = ConsoleSilence()
        connectedAt = now
        nextNotice = now + Self.firstNoticeMs
    }

    /// Oturum sürerken düzenli bakış. `notice`: ağa duyuru yapar; yapılamadıysa nedeni, yapıldıysa nil. Dönen satırlar günlüğe
    /// yazılır.
    public mutating func tick(atMs now: Int, ages: Ages, notice: () -> String?) -> [String] {
        guard let connectedAt else { return [] }
        if let received = ages.receivedMs, received >= Self.silentMs {
            return silent(atMs: now, received: received, ages: ages, connectedAt: connectedAt, notice: notice)
        }
        var lines: [String] = []
        if let since = silentSince, let received = ages.receivedMs {
            lines.append(returnedLine(atMs: now - received, since: since))
            silentSince = nil
            returnedAt = now
        }
        if let line = picture(atMs: now, ages: ages, connectedAt: connectedAt) { lines.append(line) }
        if now >= nextNotice {
            let failure = notice()
            noted(atMs: now, failure: failure)
            if reported != failure ?? "" {
                reported = failure ?? ""
                lines.append(failure.map { "PS5 için ağa duyuru yapılamıyor: \($0)" }
                    ?? "PS5 için ağa duyuru: oturum sürerken \(Self.noticeEveryMs / 60_000) dakikada bir")
            }
        }
        return lines
    }

    /// Oturum kapandı (bekçi, PS5 ya da kullanıcı). Konsol o sırada susmuşsa günlük satırı.
    public mutating func ended(atMs now: Int) -> String? {
        defer { self = ConsoleSilence() }
        guard connectedAt != nil, let since = silentSince else { return nil }
        return "PS5 sessizken oturum kapandı: \(now - since) ms'dir paket gelmiyordu (\(notices) duyuru yanıtsız)"
    }

    private mutating func silent(atMs now: Int, received: Int, ages: Ages, connectedAt: Int, notice: () -> String?) -> [String] {
        let begins = silentSince == nil
        if begins {
            silentSince = now - received
            step = 0
            notices = 0
            noticeAt = nil
        }
        guard step < Self.recoverySteps.count, received >= Self.recoverySteps[step] else { return [] }
        // Bakış geciktiyse (kuyruk meşguldü) kaçan adımlar art arda yapılmaz.
        while step < Self.recoverySteps.count, received >= Self.recoverySteps[step] { step += 1 }
        let before = lastNotice.map { "önceki duyuru \((now - $0) / 1000) sn önce" } ?? "önceki duyuru yok"
        let failure = notice()
        noted(atMs: now, failure: failure)
        if failure == nil {
            notices += 1
            noticeAt = now
        }
        guard begins else { return [] }
        return ["PS5 sustu: görüntü ve nabız birlikte kesildi (son paket \(received) ms önce, \(Self.heartbeat(ages))); "
            + "oturumun \(Self.second(now - received, connectedAt)). saniyesi; \(before); "
            + (failure.map { "ağa duyuru yapılamadı: \($0)" } ?? "ağa duyuru yapıldı")]
    }

    private mutating func noted(atMs now: Int, failure: String?) {
        nextNotice = now + Self.noticeEveryMs
        if failure == nil { lastNotice = now }
    }

    private func returnedLine(atMs back: Int, since: Int) -> String {
        "PS5 \(max(0, back - since)) ms sonra döndü ("
            + (noticeAt.map { "duyurudan \(max(0, back - $0)) ms sonra, \(notices) duyuru" } ?? "duyuru yapılamamıştı") + ")"
    }

    /// Görüntünün konsol konuşurken kesilmesi ve dönmesi.
    private mutating func picture(atMs now: Int, ages: Ages, connectedAt: Int) -> String? {
        guard let received = ages.receivedMs, let picture = ages.pictureMs else { return nil }
        if let since = pictureLostSince {
            guard picture < Self.pictureLostMs else { return nil }
            pictureLostSince = nil
            return "Görüntü \(max(0, now - picture - since)) ms sonra döndü"
        }
        guard min(picture, returnedAt.map { now - $0 } ?? picture) >= Self.pictureLostMs else { return nil }
        pictureLostSince = now - picture
        let beating = ages.heartbeatMs.map { $0 < Self.heartbeatLostMs } ?? false
        return (beating ? "Görüntü kesildi, PS5'in nabzı sürüyor" : "Görüntü kesildi, PS5'ten paket geliyor ama nabız yok")
            + " (son görüntü \(picture) ms, son paket \(received) ms önce, \(Self.heartbeat(ages))); "
            + "oturumun \(Self.second(now - picture, connectedAt)). saniyesi"
    }

    private static func heartbeat(_ ages: Ages) -> String {
        ages.heartbeatMs.map { "son nabız \($0) ms önce" } ?? "nabız hiç gelmedi"
    }

    private static func second(_ at: Int, _ connectedAt: Int) -> Int { max(0, at - connectedAt) / 1000 }
}

/// Ağa duyuru: bu cihazın çekirdeğine bir ARP yayını yaptırmak ("şu adres kimde, bana söyleyin"). Yayın, MAC adresi bilinmeyen
/// bir komşu adrese paket gönderilince çıkar; kök yetkisi, yayın (broadcast) ya da çoklu yayın izni gerekmez, paketin kendisi
/// kimseye ulaşmaz. Adresler burada seçilir; gönderen kod ince ve platforma özgüdür (`NetworkNoticeSender`).
public enum NetworkNotice {
    /// Bir duyuruda kaç adrese gönderilir: Wi-Fi yayınları alındısızdır, biri kaybolabilir.
    public static let perNotice = 2
    /// "discard" kapısı: adres kullanımda çıkarsa bile hiçbir hizmete dokunulmaz.
    public static let port: UInt16 = 9
    /// Adresler alt ağın sonundan, en çok bu kadarlık bölümden seçilir.
    static let maxSpan: UInt32 = 200

    /// Duyuru yapılamamasının nedeni; metni günlüğe yazılır (Windows ve Android'de aynı).
    public enum Refusal: String, Equatable, Sendable {
        case unknownAddress = "bu cihazın ağ adresi okunamadı"
        case notHome = "ev ağı adresi değil"
        case pointToPoint = "VPN ya da noktadan noktaya bağlantı"
        case otherSubnet = "PS5 başka bir alt ağda"
        case noRoom = "alt ağda uygun adres yok"
        case sendFailed = "gönderilemedi"
    }

    public enum Choice: Equatable, Sendable {
        case targets([String])
        case refused(Refusal)
    }

    /// Duyurunun gönderileceği adresler. `local` ve `prefix`: bu cihazın konsola giden arayüzü. `avoid`: TV gibi bilinen cihazlar.
    /// `round` her duyuruda bir artar: her seferinde başka adresler seçilir (yanıt vermeyen adresi çekirdek bir süre sormaz).
    ///
    /// Modemler adresleri çoğunlukla baştan dağıttığı için alt ağın son dörtte birinden seçilir. Modemin alışılmış adresleri
    /// (.1, .254), ağ ve yayın adresleri (.0, .255), bu cihaz, konsol ve `avoid` hiç seçilmez.
    public static func targets(local: String, prefix: Int, pointToPoint: Bool, console: String, avoid: [String], round: Int) -> Choice {
        guard let own = parse(local), let host = parse(console) else { return .refused(.unknownAddress) }
        guard isHome(own) else { return .refused(.notHome) }
        guard !pointToPoint else { return .refused(.pointToPoint) }
        guard (8...30).contains(prefix) else { return .refused(.noRoom) }
        let mask = UInt32.max << UInt32(32 - prefix)
        guard own & mask == host & mask else { return .refused(.otherSubnet) }
        let broadcast = own | ~mask
        let hosts = ~mask - 1
        let span = min(maxSpan, max(hosts / 4, min(hosts, 8)))
        let taken = Set(avoid.compactMap(parse) + [own, host])
        let free = (1...span).map { broadcast - $0 }
            .filter { !taken.contains($0) && (2...253).contains($0 & 0xff) }
        guard !free.isEmpty else { return .refused(.noRoom) }
        return .targets((0..<min(perNotice, free.count)).map { text(free[(round * perNotice + $0) % free.count]) })
    }

    static func parse(_ address: String) -> UInt32? {
        let parts = address.split(separator: ".", omittingEmptySubsequences: false)
        guard parts.count == 4 else { return nil }
        var value: UInt32 = 0
        for part in parts {
            guard part.allSatisfy({ $0.isASCII && $0.isNumber }), let octet = UInt8(part) else { return nil }
            value = value << 8 | UInt32(octet)
        }
        return value
    }

    private static func text(_ address: UInt32) -> String {
        "\(address >> 24).\(address >> 16 & 0xff).\(address >> 8 & 0xff).\(address & 0xff)"
    }

    /// 10.x, 172.16-31.x, 192.168.x.
    private static func isHome(_ address: UInt32) -> Bool {
        address >> 24 == 10 || address >> 20 == 0xac1 || address >> 16 == 0xc0a8
    }
}
