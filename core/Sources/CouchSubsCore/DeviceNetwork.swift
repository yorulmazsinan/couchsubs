// SPDX-License-Identifier: AGPL-3.0-only
// Bu cihazın kendi ağının (Wi-Fi ya da kablo) kopması. Kurallar Windows'taki CouchSubs.Core/DeviceNetwork.cs ve Android'deki
// core/DeviceNetwork.kt ile aynı; ortak deneme dosyası Fixtures/device-network.json.

import Foundation

/// Bu cihazın ev ağı koptu mu, ne zaman döndü ve konsol bağlantısının kopması bundan mı (CS-FP6D4M).
///
/// Telefonun Wi-Fi'ı her birkaç dakikada bir ~10 sn kesiliyordu; uygulama "Xbox bağlantısı koptu, Xbox'ı kabloyla bağlayın"
/// diyor, sessiz yeniden bağlanma hakkını (#1252) ağ henüz dönmeden harcıyor ve yayını durduruyordu. Karar görüntü
/// kesildikten ~12 sn sonra verilir, ağ o ana kadar dönmüş olabilir; bu yüzden son kesintinin başı ve sonu saklanır.
public struct DeviceNetworkState: Equatable, Sendable {
    /// Kesinti son kareden en çok bu kadar önce başlamış olabilir: son kareler arabellekten gelir, sistem bildirimi de
    /// geciktiği için zamanlar tam örtüşmez.
    public static let leadMs = 5000
    /// Ağ döndükten sonra yeniden denemeden önce beklenen süre (adres var, yönlendirme ve DNS henüz hazır olmayabilir).
    public static let returnSettleMs = 2000
    /// Ağ yokken adreslere bu aralıkla yeniden bakılır.
    public static let pollMs = 1000
    /// Ağ bu sürede dönmezse yeniden bağlanma bırakılır (PS5'in ağ denemelerindeki 15 dk sınırıyla aynı).
    public static let maxWaitMs = 900_000
    /// Kopma bu cihazın ağından olduğunda Xbox'a sessiz yeniden bağlanma sınırı: `retryWindowMs` (30 dk) içinde en çok bu
    /// kadar. Telefonun Wi-Fi'ı 1-2 dakikada bir gidip gelen kullanıcıda #1252'nin iki hakkı üç dakikada bitiyordu; sınırsız
    /// da değildir, her deneme Xbox'ta "uzaktan yürütme" bildirimi çıkarır.
    public static let maxRetries = 10
    public static let retryWindowMs = 1_800_000

    public struct Outage: Equatable, Sendable {
        public let lostMs: Int
        /// Ağ döndüyse anı; hâlâ yoksa nil.
        public internal(set) var returnedMs: Int?

        public func seconds(nowMs: Int) -> Int { max(0, (returnedMs ?? nowMs) - lostMs) / 1000 }
    }

    public enum RetryStep: Equatable, Sendable {
        case ready
        case wait(ms: Int)
        case giveUp
    }

    /// Son kesinti. Kesintiler sırayla geldiği için karar yalnız sonuncuya bakar: o ilgisizse öncekiler de ilgisizdir.
    public private(set) var outage: Outage?
    /// Ağ en az bir kez görüldü. Adresi hiç okunamayan cihazda (ör. telefonun kendi erişim noktası) "ağ yok" denmez.
    private var seen = false

    public init() {}

    public var isOffline: Bool { outage.map { $0.returnedMs == nil } ?? false }

    /// `online`: cihazın ev ağında adresi var. Durum değiştiyse true.
    @discardableResult
    public mutating func update(online: Bool, atMs now: Int) -> Bool {
        if online {
            seen = true
            guard isOffline else { return false }
            outage?.returnedMs = now
            return true
        }
        guard seen, !isOffline else { return false }
        outage = Outage(lostMs: now)
        return true
    }

    /// Bu kopma cihazın kendi ağından mı; öyleyse kesinti. `lastFrameMs`: bağlantının son karesi (kare gelmediyse ya da
    /// `attemptMs`ten eskiyse sayılmaz), `attemptMs`: bağlantı denemesinin başı. Görüntü geldiyse kesinti son kare
    /// sıralarında ya da sonra başlamış olmalı; gelmediyse deneme sürerken ağ yok olmalı.
    public mutating func cause(lastFrameMs: Int?, attemptMs: Int) -> Outage? {
        guard let outage else { return nil }
        guard let frame = lastFrameMs, frame >= attemptMs else {
            return (outage.returnedMs ?? .max) >= attemptMs ? outage : nil
        }
        if outage.lostMs >= frame - Self.leadMs { return outage }
        // Görüntü "ağ yok" derken de geldi: okunan adresler konsola giden yolu göstermiyor. Ağ yeniden görülene dek sayılmaz.
        if outage.returnedMs == nil {
            self.outage = nil
            seen = false
        }
        return nil
    }

    /// Yeniden denemeden önce: ağ varsa hemen, yoksa dönene kadar (en çok `maxWaitMs`) beklenir.
    public func retryStep(waitingSinceMs since: Int, nowMs now: Int) -> RetryStep {
        guard let outage else { return .ready }
        guard let returned = outage.returnedMs else {
            return now - since >= Self.maxWaitMs ? .giveUp : .wait(ms: Self.pollMs)
        }
        let left = returned + Self.returnSettleMs - now
        return left > 0 ? .wait(ms: left) : .ready
    }

    // MARK: - Günlük satırları (dört platformda aynı biçim)

    /// Kopma cihazın ağından: süre, ağın dönüp dönmediği ve kaçıncı yeniden bağlanma olduğu.
    public static func dropLine(seconds: Int, offline: Bool, attempt: Int) -> String {
        "\(consoleLine(seconds: seconds, offline: offline)); sessiz yeniden bağlanma hakkından düşülmedi (\(attempt)/\(maxRetries))"
    }

    public static func returnedLine(seconds: Int) -> String { "bu cihazın ağı döndü (\(seconds) sn sonra); yeniden bağlanılıyor" }

    public static let limitLine =
        "bu cihazın ağı \(retryWindowMs / 60_000) dk içinde \(maxRetries) kezden çok koptu: yeniden denenmiyor, yayın durdu"

    public static let waitLimitLine = "bu cihazın ağı \(maxWaitMs / 60_000) dk içinde dönmedi: yeniden denenmiyor, yayın durdu"

    /// PS5/PS4 kopması cihazın ağından (yeniden deneme kuralı değişmez, yalnız ekrandaki neden).
    public static func consoleLine(seconds: Int, offline: Bool) -> String {
        "bu cihazın ağı koptu (\(seconds) sn\(offline ? ", henüz dönmedi" : "")), kopma nedeni: cihazın ağı"
    }
}

/// Sürecin ağ durumu. `SenderAddressWatcher` çalıştığı sürece besler (ayrı bir ağ dinleyicisi yoktur); izleyici yoksa ağ hep
/// var sayılır. Konsol oturumu karar verirken ve beklerken adreslere kendisi de yeniden baktırır: sistemin ağ bildirimi
/// kopmadan birkaç saniye sonra gelebiliyor.
public final class DeviceNetwork: @unchecked Sendable {
    public static let shared = DeviceNetwork()

    private let lock = NSLock()
    private let clock: @Sendable () -> Int
    private var state = DeviceNetworkState()
    private var owner: ObjectIdentifier?
    private var read: (@Sendable () -> [String])?

    public init(clock: @escaping @Sendable () -> Int = { Int(ProcessInfo.processInfo.systemUptime * 1000) }) {
        self.clock = clock
    }

    private func locked<T>(_ body: () -> T) -> T {
        lock.lock()
        defer { lock.unlock() }
        return body()
    }

    /// İzleyici başladı: ağ durumu onun okuduğu adreslerden bilinir.
    func attach(_ watcher: AnyObject, read: @escaping @Sendable () -> [String]) {
        locked {
            owner = ObjectIdentifier(watcher)
            self.read = read
            state = DeviceNetworkState()
        }
        refresh()
    }

    /// İzleyici durdu (yerine yenisi geçtiyse yenisine dokunulmaz).
    func detach(_ watcher: AnyObject) {
        locked {
            guard owner == ObjectIdentifier(watcher) else { return }
            owner = nil
            read = nil
            state = DeviceNetworkState()
        }
    }

    /// Adreslere yeniden bakar.
    public func refresh() {
        guard let (watched, read) = locked({ owner.flatMap { owner in self.read.map { (owner, $0) } } }) else { return }
        // Kendi kendine verilen adres (169.254.x) ağ değildir: kabloyla bağlı iPhone Mac'te hep böyle bir adres taşır.
        let online = read().contains { !$0.hasPrefix("169.254.") }
        locked { if owner == watched { state.update(online: online, atMs: clock()) } }
    }

    /// Bu kopma cihazın kendi ağından mı (bkz. `DeviceNetworkState.cause`): kesintinin süresi (sn) ve ağ hâlâ yok mu.
    public func cause(lastFrameMs: Int?, attemptMs: Int) -> (seconds: Int, offline: Bool)? {
        refresh()
        return locked {
            state.cause(lastFrameMs: lastFrameMs, attemptMs: attemptMs).map { ($0.seconds(nowMs: clock()), $0.returnedMs == nil) }
        }
    }

    public func retryStep(waitingSinceMs since: Int) -> DeviceNetworkState.RetryStep {
        refresh()
        return locked { state.retryStep(waitingSinceMs: since, nowMs: clock()) }
    }

    public var isOffline: Bool { locked { state.isOffline } }

    /// Son kesintinin süresi (sn).
    public var lastOutageSeconds: Int { locked { state.outage?.seconds(nowMs: clock()) ?? 0 } }

    public var nowMs: Int { clock() }
}

/// PS5/PS4 oturumunun son kopması bu cihazın ağından mı. Yeniden deneme kuralı değişmez (PS5 oturumu ağ kopmasında zaten
/// 15 dk boyunca dener); yalnız ekranda ve TV notunda "PS5'e ulaşılamıyor" yerine doğru neden yazar.
public struct DeviceNetworkDrop: Sendable {
    /// Görüntü bekçisi oturumu en geç bu kadar kare boşluğundan sonra kapatır (`PictureWatchdog.stallAfter`): akış sürerken
    /// kopan bağlantının son karesi bundan eski değildir.
    public static let pictureStallMs = 15_000

    public enum Event: Equatable, Sendable {
        case connecting, streaming
        /// Nedeni ağ olabilecek kopma: PS5 bulunamadı, bağlantı koptu, görüntü durdu, denemeler tutmadı.
        case networkDrop
        /// Nedeni PS5'in söylediği kopma (reddetti, kapattı, şifre istedi…).
        case otherDisconnect
    }

    /// Son kopma bu cihazın ağından.
    public private(set) var active = false
    private var attemptMs = 0
    private var wasStreaming = false

    public init() {}

    /// Yeni kopma cihazın ağındansa günlüğe yazılacak satır döner (aynı kesintinin sonraki denemelerinde nil).
    public mutating func note(_ event: Event, network: DeviceNetwork = .shared) -> String? {
        switch event {
        case .connecting:
            attemptMs = network.nowMs
            wasStreaming = false
        case .streaming:
            wasStreaming = true
            active = false
        case .otherDisconnect:
            wasStreaming = false
            active = false
        case .networkDrop:
            let cause = network.cause(lastFrameMs: wasStreaming ? network.nowMs - Self.pictureStallMs : nil, attemptMs: attemptMs)
            let known = active
            wasStreaming = false
            active = cause != nil
            if let cause, !known { return DeviceNetworkState.consoleLine(seconds: cause.seconds, offline: cause.offline) }
        }
        return nil
    }
}
