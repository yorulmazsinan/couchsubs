// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation

/// GTA 6'nın sol kenardaki bilgi ve ipucu kutusu (#1897, Android beta.135, PS5: dükkâna girince çıkan "Dirt Merchants offers
/// exclusive builds…", "Specialty garages ☆ will be marked…"). Koyu, yarı saydam lacivert kutu hep aynı yerde başlar: sol
/// üst köşesi x 0,0167, y 0,2667; boyu satır sayısına (1-6), eni yazıya göre değişir (gerçek karelerde ve bir saatlik oyun
/// kaydında 34 ayrı kutuda aynı). Oyunun hazır "Help" alanı (y 0,02-0,28) kutunun yalnız üst kenarına değiyor; kutuyu
/// otomatik bulucu buluyor ama dükkânın tabelalarıyla birlikte menü sanıyor, alanlar kutuyu ortasından kesiyor, kesik
/// satırlar atılıyordu ("yazı okunmadı, menü (okunan 3: kenar 3; atılan: «They s-», «offer»)").
///
/// Kutu kareden, köşesi, düz zemini, dört kenarı ve içindeki açık yazıyla tanınır (`find`; oyuna bakılmaz, köşe çizgisi ve
/// satır adımı yeter: 77 gerçek karede ve 290 başka görüntüde yanlış bulma yok). Bulunan kutu kendi alanıdır (`areaId`): bütün paragraf
/// kutunun içinde tek seferde çevrilir (`lines`, `RegionWatcher`), türü yardımdır (`ScreenTextKind.help`).
/// Windows (InfoBox.cs) ve Android (InfoBox.kt) aynı; ortak deneme dosyası Fixtures/info-box.json.
public enum InfoBox {
    /// Bulunan kutunun ek alan kimliği ("auto-" önekli: ekran kilidine girer) ve günlükteki adı.
    public static let areaId = "auto-box"
    public static let areaName = "Info box"

    static func isBox(_ id: String) -> Bool { id == areaId }

    /// Günlük satırları (kutu belirince ve kalkınca bir kez).
    static func foundLine(_ r: CropRegion) -> String {
        "bilgi kutusu bulundu: " + [r.left, r.top, r.right, r.bottom].map { "%\(Int(($0 * 100).rounded()))" }.joined(separator: " ")
    }
    static let goneLine = "bilgi kutusu kalktı"

    /// Sol üst köşe (karenin enine ve boyuna oranla), tek satırlık kutunun boyu ve satır adımı (boya oranla).
    static let left = 0.01667, top = 0.2667, oneLine = 0.0448, pitch = 0.0286
    static let maxLines = 6
    /// Kutunun en az ve en çok eni (kareye oranla).
    static let minWidth = 0.07, maxRight = 0.36
    /// Zemin: en çok bu parlaklık; bir satırın/sütunun noktaları ortancaya bu kadar yakın.
    static let darkest = 100, tolerance = 14, smooth = 10
    /// Kenarda içerisi dışarıdan ya da çizgiden en az bu kadar ayrılır.
    static let edgeStep = 5

    /// Karede bilgi kutusunun yeri (kareye oranla); yoksa nil. `luma`: (x, y) noktasının parlaklığı (0-255, tam aralık).
    static func find(width: Int, height: Int, luma: (Int, Int) -> Int) -> TextBox? {
        guard height >= 480, let corner = corner(width: width, height: height, luma: luma) else { return nil }
        let (h, w) = (Double(height), Double(width))
        let (x, t, ix, ground) = (corner.x, corner.top, corner.inside, corner.ground)
        let d = px(0.0028, height), p = px(0.0048, height), g = px(0.0032, height), step = max(1, height / 540)
        let stub = Swift.stride(from: ix, to: x + Int((minWidth * w).rounded()), by: step).map { $0 }
        // Satır sayısı: zemin sütunu kesintisiz, alt kenar en belirgin olan boy.
        var best: (score: Int, bottom: Int)?
        for n in 1...maxLines {
            let b = t + Int(((oneLine + Double(n - 1) * pitch) * h).rounded())
            guard b + g < height else { break }
            let ys = Swift.stride(from: t + p, to: b - p, by: step).map { $0 }
            if share(ys, { abs(luma(ix, $0) - ground) <= tolerance }) < 0.95 { break }
            let strip = stub.map { luma($0, b - g) }
            let middle = median(strip)
            let flat = share(strip) { abs($0 - middle) <= smooth }
            let bottom = edge(b, inward: -1, stub, depth: g, height: height, luma: luma)
            let side = share(ys) { y in
                let inner = luma(ix, y)
                return max(abs(luma(x, y) - inner), abs(luma(max(0, x - d), y) - inner)) >= 8
            }
            let score = Int((bottom * 100).rounded())
            if flat >= 0.6, bottom >= 0.8, side >= 0.7, score > best?.score ?? -1 { best = (score, b) }
        }
        guard let b = best?.bottom else { return nil }
        // Sağ kenar: yazının üstündeki ve altındaki boş şerit nereye kadar düz sürüyor.
        let limit = Int(maxRight * w)
        func walk(_ y: Int) -> Int {
            var level = Double(ground), reach = x, misses = 0
            for cx in Swift.stride(from: ix, to: limit, by: step) {
                let value = Double(luma(cx, y - 1) + luma(cx, y) + luma(cx, y + 1)) / 3
                if abs(value - level) <= Double(smooth) {
                    level += (value - level) * 0.2
                    reach = cx
                    misses = 0
                } else {
                    misses += 1
                    if misses > 3 { break }
                }
            }
            return reach
        }
        let upper = walk(t + p), lower = walk(b - g)
        let narrowest = minWidth * w
        var r = Double(min(upper, lower) - x) >= narrowest ? min(upper, lower) : max(upper, lower)
        guard Double(r - x) >= narrowest else { return nil }
        let ys = Swift.stride(from: t + p, to: b - p, by: step).map { $0 }
        // Şerit kutunun dışında da düz sürebilir (karanlık sahne): içerideki ilk dik kenar çizgisi kutunun sağıdır.
        for cx in Swift.stride(from: x + Int(narrowest), through: min(r, width - d - 2), by: 1) {
            let here = ys.map { luma(cx, $0) }, before = ys.map { luma(cx - d, $0) }
            let (m, n) = (median(here), median(before))
            guard share(here, { abs($0 - m) <= tolerance }) >= 0.9, share(before, { abs($0 - n) <= tolerance }) >= 0.9 else { continue }
            let up = share(here.indices) { here[$0] - before[$0] >= edgeStep }
            let down = share(here.indices) { before[$0] - here[$0] >= edgeStep }
            if max(up, down) >= 0.8 { r = cx; break }
        }
        // İçerik: koyu zeminde açık yazı; sol iç boşluk temiz.
        var ink = 0, mid = 0, count = 0, clear = 0, margin = 0
        let marginEnd = x + px(0.0125, height)
        for y in ys {
            for cx in Swift.stride(from: ix, to: r, by: step) {
                let value = luma(cx, y)
                count += 1
                if value >= ground + 90 { ink += 1 } else if value >= ground + 60 { mid += 1 }
                if cx < marginEnd {
                    margin += 1
                    if abs(value - ground) <= tolerance { clear += 1 }
                }
            }
        }
        guard count > 0, margin > 0 else { return nil }
        let inked = Double(ink) / Double(count)
        guard inked >= 0.03, inked <= 0.4, Double(mid) / Double(count) <= 0.12, Double(clear) / Double(margin) >= 0.9 else { return nil }
        return TextBox(left: Double(x) / w, top: Double(t) / h, right: Double(r + 1) / w, bottom: Double(b + 1) / h)
    }

    /// Kutunun köşesi: koyu zemin ve üst kenar (ucuz ön denetim; çoğu karede burada biter).
    static func corner(width: Int, height: Int, luma: (Int, Int) -> Int) -> (x: Int, top: Int, inside: Int, ground: Int)? {
        let x = Int((left * Double(width)).rounded()), t = Int((top * Double(height)).rounded())
        let p = px(0.0048, height), step = max(1, height / 540), ix = x + px(0.0065, height)
        let ground = median(Swift.stride(from: t + p, to: t + px(oneLine, height) - p, by: step).map { luma(ix, $0) })
        guard ground <= darkest else { return nil }
        let stub = Swift.stride(from: ix, to: x + Int((minWidth * Double(width)).rounded()), by: step).map { $0 }
        return edge(t, inward: 1, stub, depth: p, height: height, luma: luma) >= 0.8 ? (x, t, ix, ground) : nil
    }

    /// Boya oranla verilen uzunluk piksel olarak, en az 1.
    private static func px(_ share: Double, _ height: Int) -> Int { max(1, Int((share * Double(height)).rounded())) }

    /// `y`'deki yatay kenar: içerisi (`inward` yönünde `depth` ötede) kenardaki çizgiden ya da dışarıdan ayrılan nokta payı.
    private static func edge(_ y: Int, inward: Int, _ xs: [Int], depth: Int, height: Int, luma: (Int, Int) -> Int) -> Double {
        let q = px(0.002, height), out = y - inward * (px(0.0028, height) + q)
        return share(xs) { x in
            let inner = luma(x, y + inward * depth)
            if abs(luma(x, out) - inner) >= edgeStep { return true }
            return (-q...q).contains { abs(luma(x, y + $0) - inner) >= edgeStep }
        }
    }

    private static func share<T: Collection>(_ items: T, _ matches: (T.Element) -> Bool) -> Double {
        items.isEmpty ? 0 : Double(items.reduce(0) { $0 + (matches($1) ? 1 : 0) }) / Double(items.count)
    }

    private static func median(_ values: [Int]) -> Int {
        guard !values.isEmpty else { return 255 }
        let sorted = values.sorted()
        return (sorted[(sorted.count - 1) / 2] + sorted[sorted.count / 2]) / 2
    }

    /// `find`, görüntüden: önce yalnız köşe kesilir, köşe tutarsa kutunun durabileceği yer.
    static func find(_ frame: CGImage) -> TextBox? {
        let (w, h) = (Double(frame.width), Double(frame.height))
        func cut(right: Double, bottom: Double) -> GamePhonePixels? {
            GamePhonePixels(frame, in: CGRect(x: 0, y: (top - 0.01) * h, width: right * w, height: (bottom - top + 0.01) * h))
        }
        func luma(_ pixels: GamePhonePixels) -> (Int, Int) -> Int {
            { x, y in
                let i = pixels.offset(x, y)
                return min(255, (299 * Int(pixels.bytes[i]) + 587 * Int(pixels.bytes[i + 1]) + 114 * Int(pixels.bytes[i + 2])) / 1000)
            }
        }
        guard frame.height >= 480, let head = cut(right: left + minWidth + 0.005, bottom: top + oneLine),
              corner(width: frame.width, height: frame.height, luma: luma(head)) != nil,
              let whole = cut(right: maxRight + 0.01, bottom: top + oneLine + Double(maxLines) * pitch + 0.01) else { return nil }
        return find(width: frame.width, height: frame.height, luma: luma(whole))
    }

    // MARK: - İzleme

    /// Kutunun izi: art arda iki örnekte aynı yerde bulununca açılır, `holdMs` görülmeyince kapanır. Açık kutunun yeri ancak
    /// iki örnekte aynı yeni ölçümle değişir (oynayan sahnede sağ kenar tek örnekte geniş ölçülebiliyor).
    struct Track {
        static let holdMs = 700
        static let near = 0.006
        private(set) var box: TextBox?
        private var pending: TextBox?
        /// Kutunun son görüldüğü an (`next`'in `now`'ı).
        private(set) var seenAt = 0

        mutating func next(_ found: TextBox?, now: Int) -> TextBox? {
            guard let found else {
                pending = nil
                if box != nil, now - seenAt >= Self.holdMs || now < seenAt { box = nil }
                return box
            }
            if let box, Self.same(box, found) {
                seenAt = now
                pending = nil
                return box
            }
            if let last = pending, Self.same(last, found) {
                box = TextBox(left: found.left, top: found.top, right: min(last.right, found.right), bottom: found.bottom)
                pending = nil
                seenAt = now
            } else {
                pending = found
                // Boyu aynı, yalnız sağ kenarı başka ölçülen kutu yerinde duruyor.
                if let box, abs(box.bottom - found.bottom) <= Self.near { seenAt = now }
            }
            return box
        }

        static func same(_ a: TextBox, _ b: TextBox) -> Bool {
            abs(a.right - b.right) <= near && abs(a.bottom - b.bottom) <= near
        }
    }

    // MARK: - Okuma

    /// Kutu varken onunla kesişen hazır alan ("Help") o turda okunmaz: kutunun üst satırını kesik okuyordu.
    static func first(_ areas: [ExtraArea]) -> [ExtraArea] {
        guard let box = areas.first(where: { isBox($0.id) })?.region else { return areas }
        return areas.filter { area in
            let r = area.region
            return !GameAreaPresets.isPreset(area.id)
                || min(r.right, box.right) <= max(r.left, box.left) || min(r.bottom, box.bottom) <= max(r.top, box.top)
        }
    }

    /// Kutu ekrandayken menü dışındaki otomatik alanın okumasından (satır kutuları `region`'a oranla) atılanlar: kutunun
    /// satırları (kutuyu kendi alanı okur) ve tabelalar. Kutu varken oyun sürüyor: arayüz sözlüğünde olmayan, küçük harfsiz
    /// satır dükkânın tabelası ya da ürün etiketidir ("LUBRICANTS", "ZENITH", "COOLANT"). Sağ alttaki tuş çubuğunun yeri
    /// (`promptLeft`, `promptTop`) ve bilinen komutlar ("RECENTER L3") kalır.
    static func outside(_ reading: Reading, region: CropRegion, box: CropRegion?) -> Reading {
        guard let box else { return reading }
        let kept = reading.lines.filter { line in
            let place = line.box.map { own in
                (x: region.left + (own.left + own.right) / 2 * (region.right - region.left),
                 y: region.top + (own.top + own.bottom) / 2 * (region.bottom - region.top))
            }
            if let place, place.x >= box.left, place.x <= box.right, place.y >= box.top, place.y <= box.bottom { return false }
            if let place, place.x >= promptLeft, place.y >= promptTop { return true }
            let plain = IconText.plain(line.text)
            return !plain.contains(where: \.isLetter) || plain.contains(where: \.isLowercase)
                || ScreenTextKind.isButtonBarLine(line.text) || UiCommands.translateLabelLoosely(plain) != nil
        }
        return kept.count == reading.lines.count ? reading : Reading(lines: kept)
    }
    static let promptLeft = 0.6, promptTop = 0.75

    /// Kutudan okunan satırlar: aynı sıradaki parçalar soldan sağa birleşir (kalın ilk sözcükler ya da simge satırı
    /// bölebiliyor); sırada `farGap`'ten uzakta kalan parça kutunun dışındaki sahne yazısıdır, atılır. Cümlenin içindeki,
    /// başındaki ve sonundaki oyun simgesi (garaj yıldızı, motosiklet, kumanda tuşu) resmiyle korunur
    /// (`ButtonIcons.marker`): yazı tanıma simgeyi "I", "1", "•" okuyor ya da yerini boş bırakıyor, harf çeviriye girip
    /// anlamsız kalıyordu. `frame`: okunan alanın (kutunun) görüntüsü; `region` alanın karedeki yeri.
    static func lines(_ reading: Reading, frame: CGImage?, region: CropRegion) -> [TextLine] {
        let marked = reading.withButtonIcons().lines
        guard marked.allSatisfy({ $0.box != nil }) else { return marked }
        // Satır adımı alanın enine oranla (kare 16:9).
        let unit = pitch * 9 / 16 / max(1e-9, region.right - region.left)
        var rows: [[TextLine]] = []
        for line in marked.sorted(by: { $0.box!.top < $1.box!.top }) {
            let box = line.box!
            if let index = rows.firstIndex(where: { row in
                let other = row[0].box!
                return min(other.bottom, box.bottom) - max(other.top, box.top) >= 0.5 * min(other.bottom - other.top, box.bottom - box.top)
            }) { rows[index].append(line) } else { rows.append([line]) }
        }
        return rows.compactMap { row -> TextLine? in
            var joined: TextLine?
            for line in row.sorted(by: { $0.box!.left < $1.box!.left }) {
                guard line.box!.left - (joined?.box!.right ?? textMargin * unit) <= farGap * unit else { break }
                guard let all = joined else { joined = line; continue }
                var made = TextLine(all.text + " " + line.text, box: all.box!.union(line.box!),
                                    confidence: [all.confidence, line.confidence].compactMap { $0 }.min())
                if let a = all.words, let b = line.words { made.words = a + b }
                let icons = (all.icons ?? []) + (line.icons ?? [])
                made.icons = icons.isEmpty ? nil : icons
                joined = made
            }
            guard var line = joined else { return nil }
            if let frame { line = withIcons(line, frame: frame, unit: unit, pitchPx: pitch / max(1e-9, region.bottom - region.top) * Double(frame.height)) }
            return !(line.icons ?? []).isEmpty || line.text.contains { $0.isLetter || $0.isNumber } ? line : nil
        }
    }

    /// Yazının kutudaki sol kenarı (kutunun solundan) ve sırada yan yana iki parçanın en çok aralığı; satır adımına oranla.
    static let textMargin = 0.55, farGap = 2.4
    /// Kutunun kenar çizgisi simge aramasına girmez.
    static let edgeMargin = 0.3
    /// İki sözcük arasında bu kadar (satır adımına oranla) boşluk varsa arada okunmamış simge aranır (olağan boşluk 0,26).
    static let iconGap = 1.1
    /// Simge şeklinin boyu (satır adımına oranla) ve en/boy oranı. Harf ya da rakam okunan yerde şekil büyük harften (0,6)
    /// uzun olmalı (`letterMin`); boşlukta ve noktalama okunan yerde küçük simge de (kalp, yatak) olur (`iconMin`).
    static let iconMin = 0.4, letterMin = 0.64, iconMax = 1.25, iconSlim = 0.6, iconWide = 1.9

    private static func withIcons(_ line: TextLine, frame: CGImage, unit: Double, pitchPx: Double) -> TextLine {
        guard let box = line.box, let words = line.words, !words.isEmpty, (line.icons ?? []).isEmpty, pitchPx >= 8 else { return line }
        let middle = (box.top + box.bottom) / 2, reach = 0.62 * pitchPx / Double(frame.height)
        func slot(_ left: Double, _ right: Double, _ text: String) -> IconSlot? {
            let place = TextBox(left: max(0, left), top: max(0, middle - reach), right: min(1, right), bottom: min(1, middle + reach))
            guard place.right > place.left, let ink = ButtonIcons.inkSize(frame, place) else { return nil }
            let height = Double(ink.height), ratio = Double(ink.width) / max(1, height)
            let least = text.contains { $0.isLetter || $0.isNumber } ? letterMin : iconMin
            guard height >= least * pitchPx, height <= iconMax * pitchPx, ratio >= iconSlim, ratio <= iconWide else { return nil }
            return IconSlot(box: place, text: text)
        }
        var tokens: [String] = []
        var icons: [IconSlot] = []
        func add(_ icon: IconSlot, trail: String = "") {
            tokens.append(String(ButtonIcons.marker) + trail)
            icons.append(icon)
        }
        let start = textMargin * unit, end = words[words.count - 1].box.right
        if words[0].box.left - start >= 0.7 * unit, let icon = slot(start - 0.2 * unit, words[0].box.left - 0.08 * unit, "") { add(icon) }
        for (i, word) in words.enumerated() {
            if i > 0 {
                let from = words[i - 1].box.right
                if word.box.left - from >= iconGap * unit, let icon = slot(from + 0.08 * unit, word.box.left - 0.08 * unit, "") { add(icon) }
            }
            if isGlyph(word.text) {
                let from = i > 0 ? words[i - 1].box.right + 0.08 * unit : 0
                let to = i + 1 < words.count ? words[i + 1].box.left - 0.08 * unit : 1
                if let icon = slot(max(from, word.box.left - 0.7 * unit), min(to, word.box.right + 0.7 * unit), word.text) {
                    add(icon, trail: String(word.text.reversed().prefix { ".,;:!?".contains($0) }.reversed()))
                    continue
                }
            }
            tokens.append(word.text)
        }
        if tokens.last?.first != ButtonIcons.marker, let icon = slot(end + 0.08 * unit, min(end + 1.6 * unit, 1 - edgeMargin * unit), "") { add(icon) }
        guard !icons.isEmpty else { return line }
        let whole = icons.reduce(box) { all, icon in
            TextBox(left: min(all.left, icon.box.left), top: all.top, right: max(all.right, icon.box.right), bottom: all.bottom)
        }
        return TextLine(tokens.joined(separator: " "), box: whole, confidence: line.confidence, icons: icons)
    }

    /// Simgenin okunuşu olabilecek parça: tek karakter ("I", "1", "•"; yazıdaki "&", "+" gibi imler değil), iki rakam ("13":
    /// L3) ya da harfle rakamın/imin karıştığı en çok üç karakter ("1y", "(H"). Son sözü resmi söyler (`withIcons`).
    static func isGlyph(_ text: String) -> Bool {
        let core = text.trimmingCharacters(in: CharacterSet(charactersIn: ".,;:!?"))
        guard !core.isEmpty, core.count <= 3 else { return false }
        if core.count == 1 { return !"&+-–—/=%$€£#@'\"".contains(core) }
        if core.allSatisfy(\.isNumber) { return core.count == 2 }
        return !core.allSatisfy(\.isLetter)
    }

    /// Kutunun bütün satırları tek grup: kalın başlangıç, kısa son satır ya da satır boyu oynaması paragrafı bölmez.
    static func group(_ lines: [TextLine]) -> ScreenTranslation.Group {
        let boxes = lines.compactMap(\.box)
        let heights = boxes.map { $0.bottom - $0.top }.sorted()
        let (texts, icons) = paragraphs(lines)
        var group = ScreenTranslation.Group(paragraphs: texts, box: boxes.dropFirst().reduce(boxes[0]) { $0.union($1) },
                                            lineHeight: heights[heights.count / 2],
                                            icons: icons.contains { !$0.isEmpty } ? icons : nil)
        group.rows = ScreenTranslation.rows(lines)
        return group
    }

    /// Satırlar tek cümle akışıdır; yeni parça yalnız cümle bitince, simgeyle başlayan listede ("(R2) Accelerate" / "(L2)
    /// Brake and reverse") ve nokta yerine simgeyle biten cümleden sonra ("This is your house (ev) Brian lets you…") başlar.
    static func paragraphs(_ lines: [TextLine]) -> (texts: [String], icons: [[IconSlot]]) {
        var texts: [[String]] = []
        var icons: [[IconSlot]] = []
        func upper(_ token: String?) -> Bool { token?.first?.isUppercase == true && token != "I" }
        func icon(_ token: String?) -> Bool { token?.first == ButtonIcons.marker }
        for line in lines {
            let tokens = line.text.split(separator: " ").map(String.init)
            var slots = (line.icons ?? [])[...]
            for (i, token) in tokens.enumerated() {
                let before = texts.last ?? []
                let listed = i == 0 && icon(token) && tokens.count > 1 && upper(tokens[1])
                let closed = i == 0 && SubtitleStabilizer.endsSentence(before.joined(separator: " "))
                let ended = icon(before.last) && before.count >= 4 && upper(token)
                if before.isEmpty || listed || closed || ended {
                    texts.append([])
                    icons.append([])
                }
                texts[texts.count - 1].append(token)
                if icon(token), let slot = slots.popFirst() { icons[icons.count - 1].append(slot) }
            }
        }
        return (texts.map { $0.joined(separator: " ") }, icons)
    }
}
