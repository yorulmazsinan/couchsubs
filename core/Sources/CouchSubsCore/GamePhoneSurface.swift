// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Telefonun düzleştirilmiş ekranının özgün renkleri (`GamePhoneReader.readSurface`; koyu ekran düzeltmesinden önce).
/// Telefona yapışık çeviride balonun sınırı ve zemin rengi burada aranır: düz ekranda balon dik bir dikdörtgendir, yazının
/// zemin rengi sürdükçe balonun içindeyizdir. Yazı kutusu balondan küçüktü (TV çeviriyi balonun iç boşluğunu dışarıda
/// bırakarak çiziyordu) ve rengi yazının kutusundan örnekleniyordu (harfler zemine karışıyordu).
struct GamePhoneSurface: Sendable {
    let rgba: Data
    let width: Int, height: Int

    /// Bir renk kanalı balonun zemininden en çok bu kadar sapar (sıkıştırma, kenar yumuşatma).
    static let tolerance = 14
    /// Bir sütun/satır balonun içindeyse örneklerinin en az bu kadarı zemin rengindedir.
    static let inside = 0.7
    /// Balon ekranın genişliğinin bu kadarından geniş olamaz; daha geniş çıkan arama kenarı bulamamıştır (zemin ile
    /// sohbet arka planı ayırt edilemedi).
    static let maxWidth = 0.9
    /// Yazının üstünde/altında balon en çok bu kadar satır yüksekliği sürer.
    static let maxLines = 1.6
    /// Kenar bulunamayınca yazının çevresine eklenen pay: yanlarda ekran genişliğine, üstte/altta satır yüksekliğine oranla.
    static let sidePad = 0.035, linePad = 0.45
    /// Balon yazının bir yanından en çok bu kadar (ekran genişliğine oranla) taşar; daha uzun pay kenarın bulunamadığını
    /// gösterir (karanlık sohbette soluk balon gri zeminden ayırt edilemiyor).
    static let maxSideGrowth = 0.2

    /// `text` (balonun yazısı, düz ekranda, 0–1) çevresindeki balonun sınırı, düz ekranda. Yazının zemin rengi dışarı
    /// doğru sürdükçe genişler; kenarı bulunamayan yanda yazıya sabit pay eklenir. Sonuç her zaman yazıyı içerir.
    func bubble(around text: TextBox, lineHeight: Double) -> TextBox {
        guard width > 2, height > 2, rgba.count >= width * height * 4 else { return text }
        let x0 = clamp(Int(text.left * Double(width)), 0, width - 1), x1 = clamp(Int(text.right * Double(width)), x0, width - 1)
        let y0 = clamp(Int(text.top * Double(height)), 0, height - 1), y1 = clamp(Int(text.bottom * Double(height)), y0, height - 1)
        let line = max(2, Int(lineHeight * Double(height)))
        let surface = median(x0...x1, y0...y1, skipping: nil)
        return rgba.withUnsafeBytes { raw -> TextBox in
            let p = raw.bindMemory(to: UInt8.self)
            func near(_ x: Int, _ y: Int) -> Bool {
                let i = (y * width + x) * 4
                return abs(Int(p[i]) - surface.r) <= Self.tolerance && abs(Int(p[i + 1]) - surface.g) <= Self.tolerance
                    && abs(Int(p[i + 2]) - surface.b) <= Self.tolerance
            }
            func column(_ x: Int, _ top: Int, _ bottom: Int) -> Bool {
                var hits = 0
                for y in top...bottom where near(x, y) { hits += 1 }
                return Double(hits) >= Self.inside * Double(bottom - top + 1)
            }
            func row(_ y: Int, _ left: Int, _ right: Int) -> Bool {
                var hits = 0
                for x in left...right where near(x, y) { hits += 1 }
                return Double(hits) >= Self.inside * Double(right - left + 1)
            }
            var left = x0, right = x1
            while left > 0, column(left - 1, y0, y1) { left -= 1 }
            while right < width - 1, column(right + 1, y0, y1) { right += 1 }
            let side = Int(Self.sidePad * Double(width))
            if Double(right - left) > Self.maxWidth * Double(width) {
                left = max(0, x0 - side)
                right = min(width - 1, x1 + side)
            }
            let slack = Int(Self.maxSideGrowth * Double(width))
            if x0 - left > slack { left = max(0, x0 - side) }
            if right - x1 > slack { right = min(width - 1, x1 + side) }
            let reach = Int(Self.maxLines * Double(line)), pad = Int(Self.linePad * Double(line))
            var top = y0, bottom = y1
            while top > 0, y0 - top <= reach, row(top - 1, left, right) { top -= 1 }
            while bottom < height - 1, bottom - y1 <= reach, row(bottom + 1, left, right) { bottom += 1 }
            if y0 - top > reach { top = max(0, y0 - pad) }
            if bottom - y1 > reach { bottom = min(height - 1, y1 + pad) }
            return TextBox(left: Double(left) / Double(width), top: Double(top) / Double(height),
                           right: Double(right + 1) / Double(width), bottom: Double(bottom + 1) / Double(height))
        }
    }

    /// Balonun zemin rengi (`#RRGGBB`): balonun içinde, yazının kutusu dışında kalan iç boşluğun ortanca rengi; iç boşluk
    /// yoksa yazının kutusunun ortanca rengi (harfler zeminden azdır). Sıkıştırma kırpışması kanal başına 4'e yuvarlanır.
    func background(_ bubble: TextBox, text: TextBox) -> String? {
        guard width > 2, height > 2, rgba.count >= width * height * 4 else { return nil }
        let x0 = clamp(Int(bubble.left * Double(width)), 0, width - 1)
        let x1 = clamp(Int(bubble.right * Double(width)) - 1, x0, width - 1)
        let y0 = clamp(Int(bubble.top * Double(height)), 0, height - 1)
        let y1 = clamp(Int(bubble.bottom * Double(height)) - 1, y0, height - 1)
        let inner = (x: Int(text.left * Double(width))...max(Int(text.left * Double(width)), Int(text.right * Double(width)) - 1),
                     y: Int(text.top * Double(height))...max(Int(text.top * Double(height)), Int(text.bottom * Double(height)) - 1))
        let ring = median(x0...x1, y0...y1, skipping: inner)
        let color = ring.count >= 8 ? ring : median(x0...x1, y0...y1, skipping: nil)
        func quantized(_ value: Int) -> Int { min(255, (value + 2) / 4 * 4) }
        return String(format: "#%02X%02X%02X", quantized(color.r), quantized(color.g), quantized(color.b))
    }

    /// Bölgenin (iki pikselde bir örneklenmiş) kanal kanal ortanca rengi; `skipping` içindeki pikseller sayılmaz.
    private func median(_ xs: ClosedRange<Int>, _ ys: ClosedRange<Int>,
                        skipping inner: (x: ClosedRange<Int>, y: ClosedRange<Int>)?) -> (r: Int, g: Int, b: Int, count: Int) {
        rgba.withUnsafeBytes { raw in
            let p = raw.bindMemory(to: UInt8.self)
            var channels: [[Int]] = [[], [], []]
            for y in stride(from: ys.lowerBound, through: ys.upperBound, by: 2) {
                for x in stride(from: xs.lowerBound, through: xs.upperBound, by: 2) {
                    if let inner, inner.x.contains(x), inner.y.contains(y) { continue }
                    let i = (y * width + x) * 4
                    for c in 0..<3 { channels[c].append(Int(p[i + c])) }
                }
            }
            guard !channels[0].isEmpty else { return (0, 0, 0, 0) }
            let m = channels.map { $0.sorted()[$0.count / 2] }
            return (m[0], m[1], m[2], channels[0].count)
        }
    }

    private func clamp(_ n: Int, _ low: Int, _ high: Int) -> Int { min(high, max(low, n)) }
}
