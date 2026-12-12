// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Telefon uygulamasının bellek koruması (iPhone 1.0.14, #1488, #1490, #1492, #1494: GTA 6 telefon çevirisi açıkken bellek
/// birkaç dakikada sistemin sınırına çıkıyor, iOS uygulamayı kapatıyordu). Bellek uyarısı gelince ya da bellek sınırın
/// `share` payını geçince: önbellekler boşaltılır, telefon araması birkaç saniye seyrekleşir, kare işleme kısalır (her
/// `frameStride`. kare işlenir). Çeviri kesilmez; davranış yalnız bellek sınırdayken değişir. Android aynı kural ve aynı
/// metin (`MemoryGuard.kt`).
public struct MemoryGuard: Sendable {
    /// Sınırın bu payı geçilince koruma devreye girer (sınır: ayak izi + sistemin daha verebileceği bellek).
    public static let share = 0.6
    /// Uyarıdan ya da eşik aşımından sonra telefon aramasının ve kare işlemenin seyrek kaldığı süre.
    public static let sparseMs = 5_000
    /// Seyrekken telefon aramasının aralığı bu kadar katına çıkar.
    public static let phoneSlowdown = 3
    /// Seyrekken her bu kadar kareden biri işlenir.
    public static let frameStride = 2
    /// Bellek bu aralıkla ölçülür (ölçüm ucuz ama her karede gereksiz).
    public static let checkMs = 1_000
    /// Önbellek boşaltma ve günlük satırı en çok bu aralıkla (uyarılar art arda gelir).
    public static let flushMs = 10_000

    /// Bellek sınırın bu payını geçince okuma hattı yeniden kurulur (CS-ESXRNP, CS-U6WG2E: iPhone 13'te sınır ~2,1 GB;
    /// bellek 1,5-2 saatte ~1,7 GB'ı geçip uygulama kapanıyordu, önbellek boşaltma düşürmüyordu).
    public static let rebuildShare = 0.8
    /// İki yeniden kurma arasında en az bu kadar geçer (yeniden kurma belleği düşürmüyorsa hat sürekli bozulmasın).
    public static let rebuildMs = 600_000
    /// Yeniden kurmadan bu kadar sonra bellek yeniden ölçülür ("sonra" değeri).
    public static let rebuildSettleMs = 5_000

    /// Okuma hattının yeniden kurulması: şimdi kurulmalı (`now`, ölçülen bellekle) ya da kurulduktan sonraki ölçüm (`settled`).
    public enum Rebuild: Equatable, Sendable {
        case now(beforeMB: Int)
        case settled(beforeMB: Int, afterMB: Int)
    }

    private var sparseUntil: Int?
    private var checkedAt: Int?
    private var flushedAt: Int?
    private var frames = 0
    private var rebuildCheckedAt: Int?
    private var rebuiltAt: Int?
    private var rebuiltFrom: Int?

    public init() {}

    /// Ayak izi sınırın `share` payını geçti mi. `availableMB` nil (sınır bilinmiyor) ise hayır.
    public static func overLimit(footprintMB: Int, availableMB: Int?) -> Bool {
        guard let availableMB, footprintMB > 0, availableMB >= 0 else { return false }
        return Double(footprintMB) >= share * Double(footprintMB + availableMB)
    }

    /// Ayak izi sınırın `rebuildShare` payını geçti mi (okuma hattı yeniden kurulur).
    public static func overRebuildLimit(footprintMB: Int, availableMB: Int?) -> Bool {
        guard let availableMB, footprintMB > 0, availableMB >= 0 else { return false }
        return Double(footprintMB) >= rebuildShare * Double(footprintMB + availableMB)
    }

    /// "bellek koruması: hat yeniden kuruldu (önce 1720 MB, sonra 1690 MB)". Bellek düşmüyorsa birikim hattın tuttuğu
    /// nesnelerde değil, süreç genelindedir (sistem çerçeveleri). Android aynı metin.
    public static func rebuildLine(beforeMB: Int, afterMB: Int) -> String {
        "bellek koruması: hat yeniden kuruldu (önce \(beforeMB) MB, sonra \(afterMB) MB)"
    }

    /// Günlük satırı: "bellek koruması: 1250 MB, önbellek boşaltıldı".
    public static func line(memoryMB: Int) -> String { "bellek koruması: \(memoryMB) MB, önbellek boşaltıldı" }

    /// Seyrek mi (uyarı ya da eşik aşımından beri `sparseMs` geçmedi).
    public func sparse(now: Int) -> Bool {
        guard let sparseUntil else { return false }
        return now < sparseUntil && sparseUntil - now <= Self.sparseMs
    }

    /// Telefon aramasının aralık katsayısı (1 olağan).
    public func phoneFactor(now: Int) -> Int { sparse(now: now) ? Self.phoneSlowdown : 1 }

    /// Sistem bellek uyarısı gönderdi: seyrekleşir. Önbellek boşaltılmalıysa true (en çok `flushMs`'de bir).
    public mutating func warned(now: Int) -> Bool {
        sparseUntil = now + Self.sparseMs
        return takeFlush(now: now)
    }

    /// Kare geldi: `checkMs`'de bir bellek ölçülür (`measure`: ayak izi ve sistemin verebileceği, MB). Eşik aşıldıysa
    /// seyrekleşir. Dönen `flush`: önbellek boşaltılmalı (ölçülen bellekle); `takes`: bu kare işlensin mi.
    public mutating func frame(now: Int, measure: () -> (footprintMB: Int, availableMB: Int?)) -> (takes: Bool, flush: Int?) {
        var flush: Int?
        if checkedAt.map({ now < $0 || now - $0 >= Self.checkMs }) ?? true {
            checkedAt = now
            let memory = measure()
            if Self.overLimit(footprintMB: memory.footprintMB, availableMB: memory.availableMB) {
                sparseUntil = now + Self.sparseMs
                if takeFlush(now: now) { flush = memory.footprintMB }
            }
        }
        guard sparse(now: now) else {
            frames = 0
            return (true, flush)
        }
        frames += 1
        return (frames % Self.frameStride == 1 || Self.frameStride <= 1, flush)
    }

    /// Kare geldi: `checkMs`'de bir bakılır. Bellek `rebuildShare`'i geçtiyse (en çok `rebuildMs`'de bir) `.now`: okuma hattı
    /// (okuyucular, ek alan ve ekran yazısı hafızaları) yeniden kurulmalı; `rebuildSettleMs` sonra `.settled` ile önce/sonra.
    public mutating func rebuild(now: Int, measure: () -> (footprintMB: Int, availableMB: Int?)) -> Rebuild? {
        if let checked = rebuildCheckedAt, now >= checked, now - checked < Self.checkMs { return nil }
        rebuildCheckedAt = now
        if let from = rebuiltFrom, let at = rebuiltAt {
            guard now < at || now - at >= Self.rebuildSettleMs else { return nil }
            rebuiltFrom = nil
            return .settled(beforeMB: from, afterMB: measure().footprintMB)
        }
        if let at = rebuiltAt, now >= at, now - at < Self.rebuildMs { return nil }
        let memory = measure()
        guard Self.overRebuildLimit(footprintMB: memory.footprintMB, availableMB: memory.availableMB) else { return nil }
        rebuiltAt = now
        rebuiltFrom = memory.footprintMB
        return .now(beforeMB: memory.footprintMB)
    }

    private mutating func takeFlush(now: Int) -> Bool {
        if let flushedAt, now >= flushedAt, now - flushedAt < Self.flushMs { return false }
        flushedAt = now
        return true
    }

    public mutating func reset() {
        sparseUntil = nil
        checkedAt = nil
        flushedAt = nil
        frames = 0
        rebuildCheckedAt = nil
        rebuiltAt = nil
        rebuiltFrom = nil
    }
}
