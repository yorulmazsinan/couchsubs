// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation

/// Oyuncunun elinde ya da masada duran basılı sayfa (kitap, dergi, mektup). #1385 (Android, Xbox, GTA 6 "PASSION B.C."
/// kitabı): kitap açılınca iki sayfası görünür (loş ışık, hafif eğik, koyu yazı); "SHOW TEXT" aynı metni yanda düz bir
/// okuma panelinde açar. Sayfanın yazısı otomatik ekran yazısına, hazır alanlara ve altyazı hattına giriyor, aynı metin
/// panelden ve sayfadan iki kez, sayfadan yarım yarım çevrilip üst üste çiziliyordu; ekran da menü sayılıp ("kâğıt kartı")
/// kitap kapanana dek menü kalıyor, altyazı bekletiliyordu.
///
/// Sayfa çevrilmez: yazısı eğik ve perspektiflidir, her okumada başka bölünür; oyun okunacak metni zaten düz panelde
/// verir. Sayfa bulunur (`tiles`, `ScreenTextDetector` her örnekte), okunan satırlardan sayfanın üstünde duran koyu
/// yazılılar atılır (`split`). Panelin ve tuş çubuğunun açık renkli yazısına, sayfanın önündeki beyaz altyazıya
/// dokunulmaz. Kitaba, oyuna ve metne özel bir şey yoktur. Windows (PrintedPage.cs) ve Android (PrintedPage.kt) aynı;
/// ortak deneme dosyası testdata/frames/ocr/printed-page.json.
public enum PrintedPage {
    /// Altyazı günlüğündeki atılma nedeni.
    public static let reason = "elde tutulan sayfanın yazısı (kitap, dergi)"
    /// Sayfa en az bu kadar karo (ekranın sekizde biri): okunacak kadar yakın tutulan kâğıt.
    static let minTiles = 72
    /// Kâğıdın tonunun çeyrekler açıklığı bundan büyükse kâğıt sahnenin ışığındadır. Düz arayüz kartının her yeri aynı
    /// tondadır (Lies of P eğitim kartı 1-7; GTA 6 kitabı 13-24).
    static let evenTone = 12.0
    /// Kitabın iki yaprağı arasında (cilt payı) en çok bu kadar sütun.
    static let facingGap = 4

    /// Karo ızgarasında (`ScreenTextDetector.columns` x `rows`) sayfanın karoları. `surface`: düz kâğıt zemin karosu
    /// (`paperSurface`), `text`: koyu yazılı kâğıt karosu (`paperText`), `tone`: kâğıdın karodaki ortalama tonu. Kâğıt
    /// karolarının bileşeni ekranın kenarına değmez, en az kâğıt kartı boyunda ve doluluğunda, en az `paperCardTiles`
    /// yazılı karosu var ve tonu düz değil. Her satırda bileşenin ilk karosundan sonuncusuna kadarı sayfadır (cilt payı,
    /// koyu yazı ve gölge karoları dahil). Gökyüzü, duvar ve harita kenara değer; duvar ilanı küçük, kart düzdür.
    static func tiles(surface: [Bool], text: [Bool], tone: [Double]) -> [Bool] {
        typealias Grid = ScreenTextDetector
        var page = [Bool](repeating: false, count: surface.count)
        guard surface.filter({ $0 }).count >= minTiles else { return page }
        let written = Grid.components(surface, whole: true).filter { component in
            let c = component.cells
            return c.left >= 1 && c.top >= 1 && c.right <= Grid.columns - 2 && c.bottom <= Grid.rows - 2
                && component.tiles.filter { text[$0] }.count >= Grid.paperCardTiles
        }
        let sheets = written.filter { component in
            let c = component.cells
            let tones = component.tiles.map { tone[$0] }.sorted()
            return c.right - c.left + 1 >= Grid.paperCardColumns && c.bottom - c.top + 1 >= Grid.paperCardRows
                && component.tiles.count >= minTiles && Double(component.tiles.count) >= Grid.paperCardFill * Double(c.area)
                && tones[tones.count * 3 / 4] - tones[tones.count / 4] > evenTone
        }
        // Karşı yaprak: gölgede kalan sayfa küçük ya da parçalı bulunur; bulunan sayfanın hemen yanındaysa o da sayfadır.
        let all = written.filter { component in
            sheets.contains { sheet in
                let a = component.cells, b = sheet.cells
                return a.left <= b.right + facingGap && b.left <= a.right + facingGap && a.top <= b.bottom && b.top <= a.bottom
            }
        }
        for component in all {
            for row in component.cells.top...component.cells.bottom {
                let own = component.tiles.filter { $0 / Grid.columns == row }
                guard let first = own.min(), let last = own.max() else { continue }
                for tile in first...last { page[tile] = true }
            }
        }
        return page
    }

    /// Bulunan sayfanın (`tiles`) yetiştiği yer: yanlara sayfanın eni, yukarı ve aşağı boyunun yarısı kadar geniş. Loş ışıkta
    /// karşı yaprağın ve sayfanın gölgedeki ucunun kâğıdı karo ölçüsünde kâğıt sayılmayacak kadar koyudur (kullanıcının koyu
    /// akışında kitabın yarısı), ama yazısı yine zemininden koyudur: burada satırın rengine bakılır (`split`).
    static func reach(_ page: [Bool]) -> ScreenTextDetector.Cells? {
        let columns = ScreenTextDetector.columns, rows = ScreenTextDetector.rows
        let own = page.indices.filter { page[$0] }
        guard let top = own.first.map({ $0 / columns }), let bottom = own.last.map({ $0 / columns }),
              let left = own.map({ $0 % columns }).min(), let right = own.map({ $0 % columns }).max() else { return nil }
        let width = right - left + 1, half = (bottom - top + 1) / 2
        return ScreenTextDetector.Cells(left: max(0, left - width), top: max(0, top - half),
                                        right: min(columns - 1, right + width), bottom: min(rows - 1, bottom + half))
    }

    /// Okumanın sayfada duran satırları. `place`: okunan alanın karedeki yeri, `onPage`: karedeki kutu sayfanın yanında mı
    /// (`ScreenTextDetector.onPage`), `ink`: alana oranlı kutunun yazısı koyu mu (true), açık mı (false), belirsiz mi (nil;
    /// `InkTone.pageSampler`). Koyu satır atılır; atılan satırın hemen üstündeki ya da altındaki belirsiz satır da
    /// (perspektifte iyice eğik satırın kutusu komşu satırlara taşar, rengi ölçülemez; `follows`). Açık renkli yazı hep kalır.
    static func split(_ reading: Reading, place: TextBox, onPage: (TextBox) -> Bool,
                      ink: (TextBox) -> Bool?) -> (kept: Reading, dropped: [TextLine]) {
        let on = reading.lines.indices.filter { reading.lines[$0].box.map { onPage($0.placed(in: place)) } ?? false }
        guard !on.isEmpty else { return (reading, []) }
        let inks = on.map { ink(reading.lines[$0].box!) }
        var dropped = Set(zip(on, inks).filter { $0.1 == true }.map(\.0))
        guard !dropped.isEmpty else { return (reading, []) }
        var unsure = zip(on, inks).filter { $0.1 == nil }.map(\.0)
        while let next = unsure.firstIndex(where: { i in dropped.contains { follows(reading.lines[i].box!, reading.lines[$0].box!) } }) {
            dropped.insert(unsure.remove(at: next))
        }
        return (Reading(lines: reading.lines.indices.filter { !dropped.contains($0) }.map { reading.lines[$0] }),
                dropped.sorted().map { reading.lines[$0] })
    }

    /// `box` öteki satırın hemen üstünde ya da altında mı: kısasının en az yarısı kadar yatay örtüşüyor, araları en çok bir
    /// satır boyu.
    private static func follows(_ box: TextBox, _ other: TextBox) -> Bool {
        let across = min(box.right, other.right) - max(box.left, other.left)
        let gap = max(box.top, other.top) - min(box.bottom, other.bottom)
        return across >= 0.5 * min(box.right - box.left, other.right - other.left)
            && gap <= min(box.bottom - box.top, other.bottom - other.top)
    }
}
