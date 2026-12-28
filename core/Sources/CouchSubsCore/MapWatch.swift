// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// GTA 6 haritası ekranda mı: haritanın yazısını (tuş çubuğu, `UiCommands.isMapScreen`) okuyan alanlar (CS-37EEVX, CS-M56QGJ,
/// Windows beta.135). Yanında liste paneli olmayan haritayı dedektör bulamıyor; harita yalnız okunan yazıdan anlaşılıyordu ve
/// son okumadan 3 sn sonra kapanmış sayılıyordu. Değişmeyen alan yeniden okunmadığı için harita açıkken durum 5,5 sn'de bir
/// gidip geliyordu.
///
/// Artık yazıyı okuyan alan ekranda durdukça harita sürer (her tur sonunda `settle`). Alan başka yazı ya da boş okununca harita
/// aynı turda kapanır: altyazı bekletilmez. Alan okunmadan kalktıysa (görev kartı açılınca dedektör alanları yeniden kuruyor)
/// yazıyı başka alanın okuması bir tur beklenir. Alan yalnız başka alana yol verdiyse (`release`) son okumadan sonra `holdMs`
/// beklenir. Windows (MapWatch.cs) ve Android (MapWatch.kt) aynı; ortak deneme dosyası Fixtures/map-watch.json.
struct MapWatch {
    /// Yazıyı okuyan alan yol verdiyse ya da tur dönmüyorsa harita son okumadan sonra bu kadar süre açık sayılır (ms).
    static let holdMs = 3000

    /// Son okuması haritanın yazısı olan alanlar.
    private(set) var areas = Set<String>()
    private var seenAt: Int?
    private var lost = false
    /// Yazıyı okuyan son alan okunmadan kalktı; bir sonraki tura dek beklenir.
    private var missing = false

    /// Haritanın yazısı okundu. true: ilk alan (harita yeni açıldı).
    mutating func read(_ area: String?, now: Int) -> Bool {
        seenAt = now
        lost = false
        missing = false
        guard let area else { return false }
        let first = areas.isEmpty
        return areas.insert(area).inserted && first
    }

    /// Alanın yazısı artık haritanın yazısı değil (başka yazı, boş okuma).
    mutating func lose(_ area: String) {
        if areas.remove(area) != nil, areas.isEmpty { lost = true }
    }

    /// Alan okunmuyor çünkü yazıyı başka alan okuyor; haritanın kapandığını göstermez.
    mutating func release(_ area: String) {
        areas.remove(area)
    }

    /// Tur başı: `ids` bu turda okunan, `offered` önerilen (yol verenler dahil) alanlar.
    mutating func keep(_ ids: Set<String>, offered: Set<String>) {
        if missing {
            missing = false
            lost = true
        }
        for id in areas where !ids.contains(id) {
            areas.remove(id)
            if !offered.contains(id), areas.isEmpty { missing = true }
        }
    }

    /// Tur sonu. true: harita ekranda; false: bu turda kapandı; nil: henüz belli değil.
    mutating func settle(now: Int) -> Bool? {
        if !areas.isEmpty {
            seenAt = now
            lost = false
            missing = false
            return true
        }
        guard lost else { return nil }
        lost = false
        seenAt = nil
        return false
    }

    func shown(now: Int) -> Bool { seenAt.map { now - $0 <= Self.holdMs } ?? false }

    /// Harita kapandı (günlük).
    static let closedLine = "harita kapandı: tuş çubuğu artık okunmuyor"
}
