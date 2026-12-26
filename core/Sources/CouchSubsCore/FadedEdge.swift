// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation

/// Kaydırılan okuma panelinin üst ya da alt kenarında solan satır (#1385, GTA 6 kitabının "SHOW TEXT" paneli): panel
/// yazıyı kenarda saydamlaştırıp kesiyor, satırın yalnız alt ya da üst yarısı görünüyor. Yazı tanıma onu bozuk okuyor
/// ("arter all.", "cha"), okunan parça tek başına çevrilip panelin kenarına çiziliyordu. Satır kaydırılıp bütünüyle
/// görününce okunur.
///
/// Soluk satır: sol kenarları hizalı en az `column` uzun satırın hepsinin üstünde ya da altında, onların sütununda ve
/// komşusuna yakın (kendi sol kenarına bakılmaz: soluk satırın başı okunmayabiliyor); harflerinin kontrastı o
/// satırlarınkinin en çok `faint` katı ve kenardan içeri doğru artıyor (kenardaki üçte biri en çok `ramp` katı). Paragrafın
/// altındaki düz gri not (kontrastı her yerinde aynı) kalır. Windows (FadedEdge.cs) ve Android (FadedEdge.kt) aynı.
enum FadedEdge {
    static let column = 3
    static let longWords = 5
    static let left = 0.5
    /// Soluk satır ile komşusu arasında en çok bu kadar satır boyu (paragraf arası boş satır dahil).
    static let gap = 3.5
    static let faint = 0.6
    static let ramp = 0.75
    static let samplesX = 160
    static let samplesY = 9

    /// Soluk satırların sıraları. `aspect`: alanın en/boy oranı; `contrast`: alana oranlı kutunun `samplesY` yatay
    /// diliminde harflerin zeminden en büyük farkı (yalnız aday satır varsa istenir).
    static func lines(_ lines: [TextLine], aspect: Double, contrast make: () -> (TextBox) -> [Int]) -> Set<Int> {
        var result = Set<Int>()
        guard let long = longColumn(lines, aspect: aspect), let first = long.first, let last = long.last else { return result }
        let height = long.map { $0.bottom - $0.top }.sorted()[long.count / 2]
        var contrast: ((TextBox) -> [Int])?
        for (i, line) in lines.enumerated() {
            guard let box = line.box, (first.left - box.left) * aspect <= left * height,
                  box.left < long.map(\.right).max()! else { continue }
            let above = box.bottom <= first.top + 0.25 * height && first.top - box.bottom <= gap * height
            let below = box.top >= last.bottom - 0.25 * height && box.top - last.bottom <= gap * height
            guard above || below else { continue }
            let measure = contrast ?? make()
            contrast = measure
            let own = measure(box)
            let near = (above ? Array(long.prefix(column)) : Array(long.suffix(column))).map { measure($0).max() ?? 0 }.sorted()
            let edge = (above ? own.prefix(samplesY / 3) : own.suffix(samplesY / 3)).max() ?? 0
            let peak = own.max() ?? 0
            if Double(peak) <= faint * Double(near[near.count / 2]), Double(edge) <= ramp * Double(peak) { result.insert(i) }
        }
        return result
    }

    /// Uzun satırların en kalabalık hizalı sütunu, yukarıdan aşağı; `column` satırdan azsa nil.
    static func longColumn(_ lines: [TextLine], aspect: Double) -> [TextBox]? {
        let long = lines.filter { $0.text.split(separator: " ").count >= longWords }.compactMap(\.box)
        let columns = long.map { box in long.filter { abs($0.left - box.left) * aspect <= left * (box.bottom - box.top) } }
        guard let best = columns.max(by: { $0.count < $1.count }), best.count >= column else { return nil }
        return best.sorted { $0.top < $1.top }
    }

    /// Kutunun dilimlerindeki kontrast (`luma`: görüntünün parlaklığı): dilimin en parlak noktası ile kutunun ortancası
    /// (zemin) arasındaki fark.
    static func rows(_ box: TextBox, width: Int, height: Int, luma: (Int, Int) -> Int) -> [Int] {
        guard width > 0, height > 0, box.right > box.left, box.bottom > box.top else { return [] }
        let w = Double(width), h = Double(height)
        var all: [Int] = []
        var peaks: [Int] = []
        for r in 0..<samplesY {
            let y = min(height - 1, max(0, Int((box.top + (Double(r) + 0.5) * (box.bottom - box.top) / Double(samplesY)) * h)))
            var peak = 0
            for c in 0..<samplesX {
                let x = min(width - 1, max(0, Int((box.left + (Double(c) + 0.5) * (box.right - box.left) / Double(samplesX)) * w)))
                let v = luma(x, y)
                peak = max(peak, v)
                all.append(v)
            }
            peaks.append(peak)
        }
        all.sort()
        return peaks.map { max(0, $0 - all[all.count / 2]) }
    }

    /// Okunan alanın görüntüsünden (kutular ona oranla).
    static func sampler(_ image: CGImage) -> (TextBox) -> [Int] {
        guard let pixels = GamePhonePixels(image) else { return { _ in [] } }
        return { rows($0, width: pixels.width, height: pixels.height) { InkTone.brightness(pixels, $0, $1) } }
    }

    /// Bütün karenin noktalarından; `place` okunan alanın karedeki yeri.
    static func sampler(_ pixels: GamePhonePixels, place: TextBox) -> (TextBox) -> [Int] {
        { rows($0.placed(in: place), width: pixels.width, height: pixels.height) { InkTone.brightness(pixels, $0, $1) } }
    }
}
