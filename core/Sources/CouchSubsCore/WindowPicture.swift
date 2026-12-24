// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation

/// Görüntü bilgisayardaki bir pencereden (yakalama kartı programı, OBS, chiaki) okunurken programın oyunu gösterdiği
/// dikdörtgen (CS-BZR3ZC). Okunan kare pencerenin tamamıdır: programın Türkçe bilgi paneli ("Sinyal", "Toplam bit hızı",
/// "Video gürültü azaltma"), düğmeleri ve başlık çubuğu da oyunla birlikte okunuyordu. Panel konsolun Türkçe arayüzü (#1576)
/// sanılıp bütün ekran yazısı çevirisi kapanıyor, İngilizce sanılan satırları da çevrilip oyunun üstüne çiziliyordu.
///
/// Yazıya bakılmaz: programın arayüzü yerinde durur, oyun oynar. Kare kaba bir ızgaraya bölünür; oyun oynadıkça değişen
/// gözler toplanır ve konsolun görüntüsü gibi 16:9 olan, kenarları keskin dikdörtgen bulunur (`find`). Dışında kalan
/// satırlar ekran yazısı sayılmaz (`inside`). Konsolun Türkçe ana ekranı bu dikdörtgenin içinde olduğu için eskisi gibi
/// tanınır.
///
/// Emin olunamıyorsa `region` nil'dir, hiçbir satır atılmaz: görüntü pencerenin çoğunu kaplıyor, oyun duruyor, dikdörtgen
/// 16:9 değil ya da pencere kendisi 16:9 (oyunun kendi menüsündeki küçük önizleme programın görüntüsü sanılmasın). Bulunan
/// yer pencerenin boyuna göre saklanır: tam ekrandan aynı boya dönünce, dışı aynıysa hemen kullanılır. Windows'ta aynı
/// kurallar WindowPicture.cs; ortak deneme dosyası Fixtures/window-picture.json. iPhone pencere okumaz, kullanmaz.
public final class WindowPicture: @unchecked Sendable {
    public static let columns = 80, rows = 50
    /// Gözün bir kenarındaki örnek nokta sayısı.
    public static let samples = 3
    /// İki örnek arası en az süre.
    public static let sampleIntervalMs = 250
    /// Noktanın değişmiş sayılacağı parlaklık farkı (yakalama kartının gürültüsü bunun altında).
    public static let pointChange = 12
    /// Gözün değişmiş sayılması için değişen nokta.
    public static let cellPoints = 2
    /// Gözün oynayan görüntü sayılması için değişim sayısı.
    public static let liveChanges = 3
    /// Dikdörtgen kareye oranla en az bu kadar yer kaplar.
    public static let minArea = 0.35
    /// Dikdörtgenin dışında en az bir yanda kalan göz sırası.
    public static let minMargin = 2
    /// Dikdörtgenin 16:9'dan en büyük göreli sapması (göz boyu kadar pay).
    public static let shapeTolerance = 0.08
    /// Pencerenin kendisi bu kadar 16:9 ise dikdörtgen aranmaz.
    public static let frameTolerance = 0.01
    private static let shape = 16.0 / 9
    private static let trimShare = 0.5, insideShare = 0.8, innerEdge = 0.6, outerEdge = 0.25, outsideShare = 0.25
    /// Dışarının bu payı bir örnekte birden değişirse (panel kapandı, yerleşim değişti) dikdörtgen bırakılır.
    public static let jumpShare = 0.5
    /// Dışarının oynayan payı bir gözetim aralığında bunu aşarsa dikdörtgen bırakılır.
    public static let looseShare = 0.4
    /// Dışarının gözetim aralığı (örnek sayısı).
    public static let watchSamples = 40
    /// Saklanan yer, dışındaki gözlerin en az bu payı aynıysa kullanılır.
    public static let sameShare = 0.6
    /// Saklanan en çok pencere boyu.
    private static let maxKnown = 4

    /// Izgarada bir dikdörtgen (sağ ve alt dahil değil).
    struct Cells: Equatable {
        var left: Int, top: Int, right: Int, bottom: Int
        var count: Int { (right - left) * (bottom - top) }
        func holds(_ column: Int, _ row: Int) -> Bool { column >= left && column < right && row >= top && row < bottom }
        func near(_ other: Cells) -> Bool {
            abs(left - other.left) <= 1 && abs(top - other.top) <= 1 && abs(right - other.right) <= 1 && abs(bottom - other.bottom) <= 1
        }
        var region: CropRegion {
            CropRegion(top: Double(top) / Double(WindowPicture.rows), bottom: Double(bottom) / Double(WindowPicture.rows),
                       left: Double(left) / Double(WindowPicture.columns), right: Double(right) / Double(WindowPicture.columns))
        }
    }

    private struct Size: Hashable { var width = 0, height = 0 }

    private let lock = NSLock()
    private var known: [Size: (cells: Cells, points: [UInt8])] = [:]
    private var changes = [UInt8](repeating: 0, count: WindowPicture.columns * WindowPicture.rows)
    private var last: [UInt8]?
    private var size = Size()
    private var lastSample: Int?
    private var found: Cells?
    private var candidate: Cells?
    private var watched = 0

    /// Günlük satırları (dikdörtgen bulundu, hatırlandı, bırakıldı).
    public var onLog: ((String) -> Void)?

    public init() {}

    /// Programın oyunu gösterdiği yer (kareye oranla); bilinmiyorsa nil.
    public var region: CropRegion? { lock.withLock { found?.region } }

    /// Yeni oturum ya da başka pencere: ölçüm baştan başlar, boylara göre saklanan yerler kalır.
    public func restart() {
        lock.withLock { begin(Size()) }
    }

    /// Her karede çağrılır; örnek zamanı geldiyse kareyi ölçer. Dönen değer `region`.
    @discardableResult
    public func observe(_ frame: CGImage, now: Int) -> CropRegion? {
        let (skip, region): (Bool, CropRegion?) = lock.withLock {
            guard frame.width >= Self.columns, frame.height >= Self.rows else { return (true, found?.region) }
            if size == Size(width: frame.width, height: frame.height), let before = lastSample, now >= before,
               now - before < Self.sampleIntervalMs { return (true, found?.region) }
            return (false, nil)
        }
        if skip { return region }
        guard let pixels = GamePhonePixels(frame, width: Self.columns * Self.samples, height: Self.rows * Self.samples)
        else { return self.region }
        return observe(points: ScreenTextDetector.lumas(pixels).0, width: frame.width, height: frame.height, now: now)
    }

    /// Izgaranın örnek noktaları (`columns` × `samples` genişlikte parlaklıklar) ile ölçüm.
    @discardableResult
    func observe(points: [UInt8], width: Int, height: Int, now: Int) -> CropRegion? {
        let (region, line): (CropRegion?, String?) = lock.withLock {
            var line: String?
            let next = Size(width: width, height: height)
            if size != next {
                begin(next)
                last = points
                if let kept = known[next], Self.sameOutside(kept.cells, kept.points, points) {
                    found = kept.cells
                    line = "okunan pencere: oyunun görüntü alanı hatırlandı (\(Self.describe(kept.cells))), dışındaki yazılar ekran yazısı sayılmıyor"
                }
            } else if let previous = last {
                last = points
                let changed = Self.changed(previous, points)
                for i in changes.indices where changed[i] && changes[i] < .max { changes[i] += 1 }
                if let cells = found {
                    line = watch(cells, changed)
                } else if let next = Self.find(changes, width: width, height: height) {
                    if let first = candidate, first.near(next) {
                        found = next
                        candidate = nil
                        clearChanges()
                        watched = 0
                        if known.count >= Self.maxKnown, known[size] == nil { known.removeAll() }
                        known[size] = (next, points)
                        line = "okunan pencere: oyunun görüntü alanı bulundu (\(Self.describe(next))), dışındaki yazılar ekran yazısı sayılmıyor"
                    } else {
                        candidate = next
                    }
                } else {
                    candidate = nil
                }
            } else {
                last = points
            }
            lastSample = now
            return (found?.region, line)
        }
        if let line { onLog?(line) }
        return region
    }

    private func clearChanges() {
        for i in changes.indices { changes[i] = 0 }
    }

    private func begin(_ next: Size) {
        size = next
        last = nil
        lastSample = nil
        found = nil
        candidate = nil
        watched = 0
        clearChanges()
    }

    /// Bulunan yer hâlâ geçerli mi: dışarısı topluca değiştiyse ya da oynamaya başladıysa bırakılır.
    private func watch(_ cells: Cells, _ changed: [Bool]) -> String? {
        let outside = Double(changes.count - cells.count)
        var jumped = 0, live = 0
        for row in 0..<Self.rows {
            for column in 0..<Self.columns where !cells.holds(column, row) {
                let index = row * Self.columns + column
                if changed[index] { jumped += 1 }
                if changes[index] >= Self.liveChanges { live += 1 }
            }
        }
        if Double(jumped) >= outside * Self.jumpShare || Double(live) > outside * Self.looseShare {
            known[size] = nil
            begin(size)
            return "okunan pencere: oyunun görüntü alanı bırakıldı (pencerenin yerleşimi değişti), bütün pencere okunuyor"
        }
        watched += 1
        if watched >= Self.watchSamples {
            watched = 0
            clearChanges()
        }
        return nil
    }

    private static func sameOutside(_ cells: Cells, _ before: [UInt8], _ after: [UInt8]) -> Bool {
        let changed = changed(before, after)
        var same = 0, outside = 0
        for row in 0..<rows {
            for column in 0..<columns where !cells.holds(column, row) {
                outside += 1
                if !changed[row * columns + column] { same += 1 }
            }
        }
        return outside > 0 && Double(same) >= Double(outside) * sameShare
    }

    private static func changed(_ before: [UInt8], _ after: [UInt8]) -> [Bool] {
        var changed = [Bool](repeating: false, count: columns * rows)
        guard before.count == after.count, before.count == columns * samples * rows * samples else { return changed }
        let width = columns * samples
        for row in 0..<rows {
            for column in 0..<columns {
                var points = 0
                for y in 0..<samples {
                    for x in 0..<samples {
                        let index = (row * samples + y) * width + column * samples + x
                        if abs(Int(before[index]) - Int(after[index])) > pointChange { points += 1 }
                    }
                }
                changed[row * columns + column] = points >= cellPoints
            }
        }
        return changed
    }

    /// Oynayan gözlerin (en az `liveChanges` değişim) oluşturduğu 16:9 dikdörtgen; yoksa nil. Kareden başlanır, en az
    /// oynayan kenar atıla atıla görüntünün kenarına varılır. Kenarlar keskin olmalı (hemen içi oynar, hemen dışı durur),
    /// dışarıda yalnız değişen sayı ve çizelge kadar oynama olabilir.
    static func find(_ changes: [UInt8], width: Int, height: Int) -> Cells? {
        guard width > 0, height > 0 else { return nil }
        let frame = Double(width) / Double(height)
        guard abs(frame - shape) / shape > frameTolerance else { return nil }
        func live(_ column: Int, _ row: Int) -> Bool { changes[row * columns + column] >= liveChanges }
        func rowShare(_ row: Int, _ c: Cells) -> Double {
            Double((c.left..<c.right).reduce(0) { $0 + (live($1, row) ? 1 : 0) }) / Double(c.right - c.left)
        }
        func columnShare(_ column: Int, _ c: Cells) -> Double {
            Double((c.top..<c.bottom).reduce(0) { $0 + (live(column, $1) ? 1 : 0) }) / Double(c.bottom - c.top)
        }

        var cells = Cells(left: 0, top: 0, right: columns, bottom: rows)
        while true {
            let top = rowShare(cells.top, cells), bottom = rowShare(cells.bottom - 1, cells)
            let left = columnShare(cells.left, cells), right = columnShare(cells.right - 1, cells)
            let least = min(min(top, bottom), min(left, right))
            if least >= trimShare { break }
            if top == least { cells.top += 1 } else if bottom == least { cells.bottom -= 1 }
            else if left == least { cells.left += 1 } else { cells.right -= 1 }
            if Double(cells.count) < minArea * Double(columns * rows) { return nil }
        }
        guard max(max(cells.left, columns - cells.right), max(cells.top, rows - cells.bottom)) >= minMargin else { return nil }
        let shown = frame * Double(cells.right - cells.left) / Double(columns) * Double(rows) / Double(cells.bottom - cells.top)
        guard abs(shown - shape) / shape <= shapeTolerance else { return nil }
        guard rowShare(cells.top, cells) >= innerEdge, rowShare(cells.bottom - 1, cells) >= innerEdge,
              columnShare(cells.left, cells) >= innerEdge, columnShare(cells.right - 1, cells) >= innerEdge else { return nil }
        if cells.top > 0, rowShare(cells.top - 1, cells) > outerEdge { return nil }
        if cells.bottom < rows, rowShare(cells.bottom, cells) > outerEdge { return nil }
        if cells.left > 0, columnShare(cells.left - 1, cells) > outerEdge { return nil }
        if cells.right < columns, columnShare(cells.right, cells) > outerEdge { return nil }
        var inside = 0, outside = 0
        for row in 0..<rows {
            for column in 0..<columns where live(column, row) {
                if cells.holds(column, row) { inside += 1 } else { outside += 1 }
            }
        }
        guard Double(inside) >= insideShare * Double(cells.count),
              Double(outside) <= outsideShare * Double(changes.count - cells.count) else { return nil }
        return cells
    }

    private static func describe(_ cells: Cells) -> String {
        let region = cells.region
        func percent(_ value: Double) -> Int { Int((value * 100).rounded()) }
        return "soldan %\(percent(region.left))-\(percent(region.right)), üstten %\(percent(region.top))-\(percent(region.bottom))"
    }

    /// `reading`'in (satır kutuları `region`'a oranla) merkezi görüntünün içinde olan satırları ve atılan satır sayısı. Kutusu
    /// bilinmeyen satır kalır; `picture` nil ise okuma olduğu gibi.
    public static func inside(_ reading: Reading, region: CropRegion, picture: CropRegion?) -> (kept: Reading, dropped: Int) {
        guard let picture else { return (reading, 0) }
        let kept = reading.lines.filter { line in
            guard let box = line.box else { return true }
            let x = region.left + (box.left + box.right) / 2 * (region.right - region.left)
            let y = region.top + (box.top + box.bottom) / 2 * (region.bottom - region.top)
            return x >= picture.left && x <= picture.right && y >= picture.top && y <= picture.bottom
        }
        return kept.count == reading.lines.count ? (reading, 0) : (Reading(lines: kept), reading.lines.count - kept.count)
    }

    /// Görüntünün dışında kalan dört şerit: otomatik ekran yazısı bulucusunda dışlanır (`ScreenTextDetector.sample`).
    public static func outside(_ picture: CropRegion?) -> [CropRegion] {
        guard let picture else { return [] }
        return [
            CropRegion(top: 0, bottom: picture.top, left: 0, right: 1), CropRegion(top: picture.bottom, bottom: 1, left: 0, right: 1),
            CropRegion(top: picture.top, bottom: picture.bottom, left: 0, right: picture.left),
            CropRegion(top: picture.top, bottom: picture.bottom, left: picture.right, right: 1),
        ]
    }
}
