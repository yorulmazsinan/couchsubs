// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Otomatik ekran yazısı alanlarının yeri günlükte (CS-HHF85X tanısı). Portreli bir görev kartının gövdesi soldan kesik
/// okunmuştu; alanın yeri ve solundaki karoların neden alana girmediği günlükte görünmüyordu. Yalnız metin üretir, okumayı
/// değiştirmez. Windows (AutoAreaTrace.cs) ve Android (AutoAreaTrace.kt) aynı satırları yazar; ortak deneme dosyası
/// Fixtures/auto-area-trace.json.
enum AutoAreaTrace {
    /// Önerilen alan: yeri ve hemen solundaki reddedilmiş karolar (`leftRejected`).
    struct Place: Equatable {
        let region: CropRegion
        var left = 0
    }

    /// Satırda en çok bu kadar alanın yeri yazılır.
    static let maxPlaces = 4
    /// Alanın solunda bu kadar sütuna bakılır.
    static let leftColumns = 3
    /// Reddedilen alanın karosu bu kadar süre içinde değiştiyse okunan kare ekrandakinden eski olabilir.
    static let changedMs = 1_000
    /// `rejectLine` en çok bu kadar ms'de bir yazılır.
    static let rejectIntervalMs = 5_000

    /// "x 0,53-0,82 y 0,36-0,61".
    static func place(_ region: CropRegion) -> String {
        // Karo sınırı tam ortada kalabilir (0,625); Windows ve Android gibi yukarı yuvarlanır.
        func f(_ value: Double) -> String {
            String(format: "%.2f", locale: Locale(identifier: "en_US_POSIX"), value + 1e-9).replacingOccurrences(of: ".", with: ",")
        }
        return "x \(f(region.left))-\(f(region.right)) y \(f(region.top))-\(f(region.bottom))"
    }

    /// Alanın yazısının (alan yazıdan bir karo geniş tutulur) solundaki `leftColumns` sütunda, alanın satırlarında
    /// reddedilmiş karo sayısı.
    static func leftRejected(_ region: CropRegion, isRejected: (_ column: Int, _ row: Int) -> Bool) -> Int {
        let columns = Double(ScreenTextDetector.columns), rows = Double(ScreenTextDetector.rows)
        let text = region.left + 1 / columns
        return (0..<ScreenTextDetector.rows).reduce(0) { sum, row in
            let y = (Double(row) + 0.5) / rows
            guard y > region.top, y < region.bottom else { return sum }
            return sum + (0..<ScreenTextDetector.columns).filter { column in
                let x = (Double(column) + 0.5) / columns
                return x < text && x > text - Double(leftColumns) / columns && isRejected(column, row)
            }.count
        }
    }

    /// Alan sayısı satırının (`AutoAreaLog`) eki: " (x 0,53-0,82 y 0,36-0,61, solda 3 ret; …), reddedilmiş karo 14".
    static func places(_ places: [Place], rejected: Int) -> String {
        var list = places.prefix(maxPlaces).map { place($0.region) + ($0.left > 0 ? ", solda \($0.left) ret" : "") }
        if places.count > maxPlaces { list.append("+\(places.count - maxPlaces)") }
        return (list.isEmpty ? "" : " (" + list.joined(separator: "; ") + ")") + (rejected > 0 ? ", reddedilmiş karo \(rejected)" : "")
    }

    /// Alanın satırlarının en az yarısı (en az ikisi) sol kenarda kesikse günlük satırı.
    @MainActor static func cutLine(_ region: CropRegion, lines: [TextLine]) -> String? {
        let cut = lines.filter { RegionWatcher.cutAtAreaLeftEdge($0, region: region) }
        guard cut.count >= 2, cut.count * 2 >= lines.count else { return nil }
        return "otomatik alan \(place(region)): sol kenarda kesik satır \(cut.count)/\(lines.count) (\"\(cut[0].text.prefix(30))\")"
    }

    /// Reddedilen alanın karoları az önce değiştiyse günlük satırı. `ages`: her karonun son değişiminden bu yana geçen ms.
    static func rejectLine(_ region: CropRegion, ages: [Int]) -> String? {
        let changed = ages.filter { $0 < changedMs }
        guard let newest = changed.min() else { return nil }
        return "otomatik alan \(place(region)): reddedildi, son 1 sn'de değişen karo \(changed.count)/\(ages.count) (en yenisi \(newest) ms önce)"
    }
}
