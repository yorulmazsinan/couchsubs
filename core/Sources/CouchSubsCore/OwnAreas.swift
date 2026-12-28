// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Kullanıcının kendi ek alanının kenarını aşan yazı (CS-HHF85X, CS-226Y95). Kendi alan ("Bildirim") bir görev kartının
/// ortasından geçince kart ikiye bölünüyordu: kendi alan içinde kalan parçayı kenarından kesik ("a store in Rockridge, bu /
/// which one."), otomatik ekran yazısı yalnız dışında kalan parçayı okuyor, iki yarım çeviri üst üste çiziliyordu. Artık
/// böyle yazıyı otomatik alan bütün olarak okur (`ScreenTextDetector.whole`), kendi alan o sırada yalnız
/// o yazıyı bırakır (`OwnAreaYield`); alanın içindeki başka yazı kendi alanda kalır. Yazı alanın tamamen içindeyse yalnız
/// kendi alan okur. Windows (OwnAreas.cs) ve Android (OwnAreas.kt) aynı kural ve eşikler.
public enum OwnAreas {
    /// Aynı satırın parçaları arasında en çok bu kadar satır boyu boşluk; boyları en çok `heightRatio` kat farklı (haritanın
    /// iri "124 ft" yazısı yanındaki kartın satırı değildir).
    static let sideGap = 1.5, heightRatio = 1.6
    /// Alt alta satırlar arasında en çok bu kadar satır boyu boşluk ve dar olanın en az bu kadarı yan yana örtüşür.
    static let rowGap = 1.2, columnShare = 0.2
    /// Satır alanın kenarını bu kadar satır boyundan az aşıyorsa içinde sayılır; yazı zaten bütün okunuyorsa (`held`)
    /// daha dar pay aranır (sınırdaki yazı iki okuyucu arasında gidip gelmesin).
    static let slack = 0.5, heldSlack = 0.2
    static let aspect = 16.0 / 9
    static let boxMargin = 0.01

    /// Kullanıcının kendi ek alanı: otomatik bulunmamış, hazır alan, görev satırı, kenar bildirimi ve bilgi kutusu değil.
    public static func isOwn(_ area: ExtraArea) -> Bool {
        !area.auto && !GameAreaPresets.isPreset(area.id) && area.id != MissionLine.areaId && !ScreenNotices.isNotice(id: area.id)
            && !InfoBox.isBox(area.id)
    }

    /// Oturum başındaki günlük satırı: "ek alanlar: Bildirim x 0,07-0,31 y 0,19-0,45; …"; kendi alan yoksa nil.
    public static func summary(_ areas: [ExtraArea]) -> String? {
        let own = areas.filter(isOwn)
        guard !own.isEmpty else { return nil }
        func f(_ value: Double) -> String {
            String(format: "%.2f", locale: Locale(identifier: "en_US_POSIX"), value).replacingOccurrences(of: ".", with: ",")
        }
        return "ek alanlar: " + own.map { area in
            let r = area.region
            return "\(area.name) x \(f(r.left))-\(f(r.right)) y \(f(r.top))-\(f(r.bottom))"
        }.joined(separator: "; ")
    }

    static func yieldLine(_ name: String) -> String {
        "ek alan \(name): yazı alanın kenarını aşıyor, bütünü ekran yazısı okuyor"
    }

    static func backLine(_ name: String) -> String { "ek alan \(name): kenarı aşan yazı kalktı, alanı yeniden kendisi okuyor" }

    /// Satırlar (kareye oranla) kendi alanlara göre: `cut` bir alanın kenarını aşan yazının (kart, paragraf, liste) bütün
    /// satırları, `inside` bir alanın tamamen içindeki yazının satırları. Kalan satırlar alanların dışındadır ya da okuyan
    /// alanın kendisinde de kesiktir (`clipped`: okuyan alanın kenarında kesilen satırlar; öyle yazı bütün okunmuş sayılmaz).
    static func split(_ boxes: [TextBox?], owns: [CropRegion], clipped: Set<Int> = [], held: Bool = false) -> (cut: [Int], inside: [Int]) {
        guard !owns.isEmpty else { return ([], []) }
        var cut: [Int] = [], inside: [Int] = []
        for text in texts(boxes) {
            guard clipped.isDisjoint(with: text) else { continue }
            let lines = text.map { boxes[$0]! }
            if owns.contains(where: { own in lines.allSatisfy { holds(own, $0, held: held) } }) {
                inside += text
            } else if owns.contains(where: { own in lines.contains { reaches(own, $0, held: held) } }) {
                cut += text
            }
        }
        return (cut.sorted(), inside.sorted())
    }

    /// Bilgi kutusunun (`InfoBox`) yazısı kendi alanın tamamen içinde: kutunun kenarında en az `boxMargin` boş pay vardır.
    static func holdsBox(_ own: CropRegion, _ box: CropRegion) -> Bool {
        let x = boxMargin / aspect
        return own.left <= box.left + x && own.right >= box.right - x && own.top <= box.top + boxMargin && own.bottom >= box.bottom - boxMargin
    }

    /// Satırın en az yarısı kutulardan birinin içinde.
    static func covers(_ boxes: [TextBox], _ line: TextBox) -> Bool {
        let size = max(1e-9, (line.right - line.left) * (line.bottom - line.top))
        return boxes.contains { box in
            let w = min(box.right, line.right) - max(box.left, line.left)
            let h = min(box.bottom, line.bottom) - max(box.top, line.top)
            return w > 0 && h > 0 && w * h >= 0.5 * size
        }
    }

    /// Aynı yazının satırları: yan yana parçalar ve alt alta satırlar.
    private static func texts(_ boxes: [TextBox?]) -> [[Int]] {
        var left = boxes.indices.filter { boxes[$0] != nil }
        var result: [[Int]] = []
        while !left.isEmpty {
            var text = [left.removeFirst()]
            var at = 0
            while at < text.count {
                let line = boxes[text[at]]!
                let near = left.filter { together(line, boxes[$0]!) }
                text += near
                left.removeAll(where: near.contains)
                at += 1
            }
            result.append(text)
        }
        return result
    }

    private static func together(_ a: TextBox, _ b: TextBox) -> Bool {
        let ha = a.bottom - a.top, hb = b.bottom - b.top
        let (low, high) = (min(ha, hb), max(ha, hb))
        let v = min(a.bottom, b.bottom) - max(a.top, b.top), w = min(a.right, b.right) - max(a.left, b.left)
        if v >= 0.5 * low { return high <= heightRatio * low && -w * aspect <= sideGap * high }
        return -v <= rowGap * high && w > 0 && w >= columnShare * min(a.right - a.left, b.right - b.left)
    }

    private static func pad(_ line: TextBox, held: Bool) -> (x: Double, y: Double) {
        let y = (held ? heldSlack : slack) * (line.bottom - line.top)
        return (y / aspect, y)
    }

    private static func holds(_ own: CropRegion, _ line: TextBox, held: Bool) -> Bool {
        let p = pad(line, held: held)
        return line.left >= own.left - p.x && line.right <= own.right + p.x && line.top >= own.top - p.y && line.bottom <= own.bottom + p.y
    }

    private static func reaches(_ own: CropRegion, _ line: TextBox, held: Bool) -> Bool {
        let p = pad(line, held: held)
        return line.right > own.left + p.x && line.left < own.right - p.x && line.bottom > own.top + p.y && line.top < own.bottom - p.y
    }
}

/// Kendi ek alanın kenarını aşan ve otomatik alanın GERÇEKTEN okuduğu yazılar (#1717 dersi: kimsenin okumadığı yazı
/// olmasın). Yazı çizilene dek kendi alan en çok `waitMs` bekler (varsa kesik kutusu yerinde kalır), çizilince kendi alan
/// onu bırakır; otomatik alan yazıyı reddederse kendi alan hemen, yazı kaybolursa `holdMs` sonra yeniden okur.
struct OwnAreaYield {
    struct Claim {
        /// Bütün okunan yazının blokları (kareye oranla) ve bunlardan çevirisi çizilenler.
        var boxes: [TextBox]
        var drawn: [TextBox] = []
        let since: Int
        var seen: Int
        /// Son okumada yazı yerindeydi.
        var reading = true
    }

    /// Bir kendi alanın o an bıraktığı yazı: çevirisi çizilen ve çizilmesi beklenen bloklar. `key` değişince alan baştan okunur.
    struct Taken {
        var drawn: [TextBox] = []
        var waiting: [TextBox] = []
        var key: Set<String> = []
        var isEmpty: Bool { key.isEmpty }
        var boxes: [TextBox] { drawn + waiting }
    }

    static let waitMs = 2_000
    static let holdMs = 1_000
    /// Reddedilen ya da hiç çizilmeyen yazıdan sonra bu kadar süre kendi alan beklemez (tekrarlanan ret okumayı durdurmasın).
    static let restMs = 5_000

    private(set) var claims: [String: Claim] = [:]
    private var restUntil: Int?

    /// `id` otomatik alanı okundu: kenarı aşan yazısının çizilecek blokları; boşsa böyle yazı yok.
    mutating func read(_ id: String, boxes: [TextBox], now: Int) {
        guard !boxes.isEmpty else {
            claims[id]?.reading = false
            return
        }
        var claim = claims[id] ?? Claim(boxes: boxes, since: now, seen: now)
        claim.drawn = boxes.filter { OwnAreas.covers(claim.drawn, $0) }
        claim.boxes = boxes
        claim.reading = true
        claim.seen = now
        claims[id] = claim
    }

    /// `id` otomatik alanı bu turda önerildi; `rendered`: çizili bloklarının yeri.
    mutating func offered(_ id: String, rendered: [TextBox], now: Int) {
        guard var claim = claims[id] else { return }
        if claim.reading { claim.seen = now }
        claim.drawn = claim.boxes.filter { OwnAreas.covers(claim.drawn, $0) || OwnAreas.covers(rendered, $0) }
        claims[id] = claim
    }

    /// Otomatik alanın yazısı reddedildi (kapalı tür, gürültü): kendi alan hemen yeniden okur.
    mutating func reject(_ id: String, now: Int) {
        if claims.removeValue(forKey: id) != nil { restUntil = now + Self.restMs }
    }

    mutating func expire(now: Int) {
        for (id, claim) in claims where now - claim.seen > Self.holdMs || now < claim.seen {
            if claim.drawn.isEmpty { restUntil = now + Self.restMs }
            claims[id] = nil
        }
    }

    /// Bu alanın şu an bıraktığı yazı.
    func taken(in region: CropRegion, now: Int) -> Taken {
        func here(_ box: TextBox) -> Bool {
            box.left < region.right && box.right > region.left && box.top < region.bottom && box.bottom > region.top
        }
        var taken = Taken()
        for (id, claim) in claims.sorted(by: { $0.key < $1.key }) {
            let drawn = claim.drawn.filter(here)
            let waits = now - claim.since <= Self.waitMs && now >= (restUntil ?? now)
            let waiting = waits ? claim.boxes.filter { here($0) && !OwnAreas.covers(claim.drawn, $0) } : []
            guard !drawn.isEmpty || !waiting.isEmpty else { continue }
            taken.drawn += drawn
            taken.waiting += waiting
            taken.key.insert(waiting.isEmpty ? id : id + "?")
        }
        return taken
    }
}
