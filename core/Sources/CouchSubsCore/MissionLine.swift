// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Görev/hedef satırı altyazıdan ayrı, kendi yerinde: altyazı hattının altyazı bloğundan çıkardığı satırlardan
/// (`StickyRows.removed`) konuşan adı taşımayan ve en az `settleMs` ekranda kalan satırlar görevdir. Bölgesi
/// "auto-mission" ek alanı olarak sürekli okunur, çevirisi özgün stilinde kendi yerinde görünür (RegionWatcher). Görev
/// yerinde durdukça bölge değişmez: altyazı her değiştiğinde görev kutusu yeniden gönderilmez, yanıp sönmez. Windows
/// (MissionLine.cs) ve Android (MissionLine.kt) aynı kuralları uygular.
public struct MissionLine {
    public static let areaId = "auto-mission"
    /// Satır bu kadar ekranda kalınca görev sayılır.
    public static let settleMs = 3000
    /// Bu kadar görülmeyen satır ekrandan kalkmış sayılır.
    public static let forgetMs = 1500
    /// Görev sayılmış (kendi kutusunda gösterilen) satır ancak bu kadar görülmezse kalkar (histerezis): tek okumada ya da
    /// kamera geçişinde kaçan görev satırının kutusu kalkıp gelmez, altyazı kutusu aşağı inip yeniden yukarı kaçmaz.
    /// Sinan Bey (GTA 6, beta.105): görev kutusu yanıp sönüyor, yer değiştiriyor, bazen hiç görünmüyordu. Gerçek kare
    /// okumalarında (gta6-854-gorev, pencere-kare-5-gorev) görev satırının 2 sn'lik ıskası kutuyu üç kez kaldırıp
    /// getiriyordu. Windows ve Android aynı.
    public static let holdMs = 4000
    /// Görev çevirisinin kutusu: koyu kehribar zemin, beyaz yazı. Kullanıcı bildirimi (beta.100): görev yazısının Türkçesi
    /// altyazıyla ve öbür ekran yazılarıyla aynı görünüyor, hangisinin görev olduğu anlaşılmıyordu. TV ve önizlemeler bu
    /// zemini öğenin `style`ından çizer (Windows: MissionLine.Style, Android: MissionLine.STYLE).
    public static let style = PhoneTextStyle(background: "#7A4E00", foreground: "#FFFFFF")
    /// Görev çevirisinin başındaki hedef imi (yaygın yazı tiplerinde bulunan dolu üçgen; emoji değildir).
    public static let marker = "\u{25BA} "

    private struct Track {
        var text: String
        /// Satırın okunduğu gibi hâli (günlük için).
        var source: String
        var since: Int
        var lastSeen: Int
        var box: TextBox
        /// Görev sayıldı (`settleMs` doldu): kendi kutusunda gösteriliyor; `holdMs` histerezisi ve `claim` uygulanır.
        var settled = false
        /// Yeriyle görev sayıldı (`isObjectiveRow`): konuşmanın altındaki satırda duruyor. Satırın öbür okunuşları onundur.
        var early = false
    }

    private var tracks: [Track] = []

    /// Görev sayılmış satırlar ekrandan kalktıktan sonra da hatırlanır (en çok `knownCount`, son görülmeden `knownMs`).
    /// GitHub #1735 (Windows beta.123–125, GTA 6): görev yazısı ("Find a way into the bunker") karanlık sahnede okumadan
    /// kaçıp geri geldikçe, duraklatma menüsünden ya da konuşmadan sonra yeniden belirdikçe görev kutusu `holdMs` sonra
    /// unutuluyor, satır her dönüşünde yeniden altyazı olarak gösteriliyordu (9 dakikada 26 kez). Hatırlanan görev aynı
    /// yerde (dikeyde) yeniden okununca altyazı olmaz (`claim`), beklemeden görev kutusunda gösterilir (`observe`). Cümle
    /// sonu imiyle biten satır (konuşma) hatırlanmaz. Windows (MissionLine.cs) ve Android (MissionLine.kt) aynı.
    private struct Known {
        var text: String
        var box: TextBox
        var lastSeen: Int
    }

    private var known: [Known] = []
    /// Hatırlanan görev bu kadar görülmezse unutulur (on dakika).
    public static let knownMs = 600_000
    /// En çok bu kadar görev hatırlanır (en eskisi düşer).
    public static let knownCount = 8
    /// Görevin yarım okunuşu ("Fitld a way into the"): görev metninin başıyla bu benzerlikte ve en az yarısı kadar uzunsa
    /// aynı satır sayılır.
    public static let partSimilarity = 0.8
    /// Yarım okunuş en az bu kadar karakter taşımalı.
    public static let partMinLength = 8

    /// Okunan satır görev metninin kendisi ya da yarım (baştan) okunuşu mu (sadeleştirilmiş metinler).
    static func sameObjective(_ objective: String, _ text: String) -> Bool {
        if TextMatch.isSimilar(objective, text) { return true }
        let a = Array(objective), b = Array(text)
        guard b.count >= partMinLength, b.count < a.count, 2 * b.count >= a.count else { return false }
        return TextMatch.isSimilar(String(a[0..<b.count]), text, threshold: partSimilarity)
    }

    /// Satır (kutusu karede) görevin yerinde mi: dikeyde en az yarı yüksekliği kadar örtüşür.
    private static func samePlace(_ placed: TextBox, _ box: TextBox) -> Bool {
        let height = min(placed.bottom - placed.top, box.bottom - box.top)
        let overlap = min(placed.bottom, box.bottom) - max(placed.top, box.top)
        return overlap >= 0.5 * height
    }

    /// Görevin karedeki bölgesi; görev yoksa nil.
    public private(set) var region: CropRegion?
    /// Ekranda duran görev satırlarının karedeki yeri (`settleMs` dolmadan da): TV ve OBS sayfası altyazı kutusunu bunun
    /// üstüne taşır, kutu oyundaki görev satırını örtmez. Kullanıcı bildirimi (X, beta.100–104, GTA 6): "Örtsün"de iki
    /// satırlık Türkçe İngilizce satırın ortasına göre büyüyor, alttaki görev satırının ("Get in the speedboat") üst
    /// yarısını kapatıyordu. Okuma kutusunun küçük oynaması değer değiştirmez (yeniden gönderilmez).
    public private(set) var clearance: TextBox?
    /// Son `observe`ta görev sayılmadan (`settleMs` dolmadan) ekrandan kalkan satırlar: altyazıdan da çıkarıldıkları için
    /// hiç çevrilmediler; günlüğe bir kez yazılır.
    public private(set) var dropped: [String] = []

    /// Konuşmanın alt kenarı (karede; en yenisi sonda) ve satırı: `hear` öğretir, `speechFloor` kullanır.
    private var heard: [(text: String, bottom: Double)] = []
    /// Konuşmanın yeri en az bu kadar ayrı satırdan öğrenilir; öğrenilene dek satır yeriyle görev sayılmaz.
    public static let floorMinimum = 3
    /// Son bu kadar konuşma satırına bakılır.
    public static let floorCount = 12

    /// Oyunun dili İngilizce mi (`OcrNoise.isCrumb`).
    private let english: Bool

    public init(english: Bool = true) { self.english = english }

    /// Altyazı bloğundan çıkarılan satırlar (yeri `area`'ya oranla). Görev bölgesi değiştiyse true.
    public mutating func observe(_ removed: [TextLine], area: TextBox, at time: Int) -> Bool {
        for line in removed {
            guard let box = line.box, SpeakerPrefix.split(line.text) == nil else { continue }
            let text = TextMatch.normalize(line.text)
            guard text.count >= 3 else { continue }
            let placed = box.placed(in: area)
            let early = isObjectiveRow(placed) && Self.opensObjective(line.text)
            // Aynı satırdaki görevin başka okunuşu (yarım, bozuk) ya da yerine gelen yeni görev (#1978).
            let row = liveRow(placed) ?? (early ? tracks.firstIndex {
                Self.samePlace(placed, $0.box) && Self.relation(of: line.text, to: $0.source) != .other
            } : nil)
            guard row != nil || early || Self.isCandidate(line.text, box: placed, english: english) else { continue }
            // Konuşmanın altında, görev fiiliyle başlayan imsiz satır: beklemeden görev.
            let fresh = Track(text: text, source: line.text, since: time, lastSeen: time, box: Self.widened(placed),
                              settled: true, early: true)
            if let row {
                let relation = Self.relation(of: line.text, to: tracks[row].source)
                if relation == .other, early {
                    tracks[row] = fresh
                    continue
                }
                (tracks[row].lastSeen, tracks[row].settled, tracks[row].early) = (time, true, true)
                if relation == .other { continue }
                tracks[row].box = tracks[row].box.union(Self.widened(placed))
                if relation == .fuller { (tracks[row].text, tracks[row].source) = (text, line.text) }
            } else if early {
                tracks.append(fresh)
            } else if let index = tracks.firstIndex(where: { Self.sameObjective($0.text, text) }) {
                tracks[index].lastSeen = time
                tracks[index].box = placed
            } else {
                var track = Track(text: text, source: line.text, since: time, lastSeen: time, box: placed)
                // Hatırlanan görev geri geldi: beklemeden görev kutusunda.
                if known.contains(where: { Self.samePlace(placed, $0.box) && Self.sameObjective($0.text, text) }) {
                    track.settled = true
                }
                tracks.append(track)
            }
        }
        dropped = tracks.filter { !$0.settled && time - $0.lastSeen > Self.forgetMs && $0.lastSeen - $0.since < Self.settleMs }
            .map(\.source)
        tracks.removeAll { time - $0.lastSeen > ($0.settled ? Self.holdMs : Self.forgetMs) }
        for i in tracks.indices where time - tracks[i].since >= Self.settleMs { tracks[i].settled = true }
        remember(at: time)
        // Yeriyle bilinen görev varken bölge yalnız onundur: sabit satır sanılan konuşma satırı ("importing it was the only
        // way…") bölgeye katılınca görev kutusunda konuşmanın kırıntısı ("on.") çevriliyordu (#1978).
        let rows = tracks.contains(where: \.early) ? tracks.filter(\.early) : tracks
        let shown = rows.first.map { first in rows.dropFirst().reduce(first.box) { $0.union($1.box) } }
        if let shown, let current = clearance, Self.near(shown, current) {
            // Aynı yer: değişmez.
        } else {
            clearance = shown
        }
        let settled = rows.filter(\.settled)
        var next: CropRegion?
        if let first = settled.first {
            let union = settled.dropFirst().reduce(first.box) { $0.union($1.box) }
            let line = settled.map { $0.box.bottom - $0.box.top }.min()!
            var candidate = CropRegion(top: max(0, union.top - 0.35 * line), bottom: min(1, union.bottom + 0.35 * line),
                                       left: max(0, union.left - 0.01), right: min(1, union.right + 0.01))
            // Okuma kutusunun küçük oynaması bölgeyi değiştirmez (bölge değişirse görev yeniden okunur).
            if let current = region, Self.within(candidate, current, line * 0.5) { candidate = current }
            next = candidate
        }
        guard next != region else { return false }
        region = next
        return true
    }

    /// Satır (kutusu karede) görev olabilir mi. Görev satırı ortadadır ve sözcüklerden oluşur; ekranın bir yanındaki
    /// HUD yazısı (`ScreenNotices.isNotice`: GTA 6'da arama kartının yanındaki küçük yazı) ya da okuma kırıntısı
    /// (`OcrNoise.isCrumb`) görev sayılıp kendi yerinde çevrilmez. Kullanıcı bildirimi (GitHub #882, GTA 6): telefon
    /// araması sürerken arama kartının yanında "kulaklı ar." diye küçük bir çeviri kutusu çıkıyordu.
    public static func isCandidate(_ text: String, box: TextBox, english: Bool = true) -> Bool {
        !ScreenNotices.isNotice(box) && !OcrNoise.isCrumb(text, english: english)
    }

    /// Görev sayılmış satırın okumadaki yeni okunuşları: okumadan çıkarılır (`kept`), görev satırı olarak `observe`a verilir
    /// (`claimed`). Görev satırı sabit satır süzgecinden (`StickyRows`) geçmeden de altyazıdan ayrı kalır: konuşma bitip
    /// görev tek başına kaldığında ya da ıskadan sonra geri geldiğinde altyazı kutusunda çevrilmez ("Get in the Speedboat"
    /// altyazı ile görev kutusu arasında gidip geliyordu), sabit satır süzgecinin geri gelen görevi "yeni" sayıp konuşmayı
    /// sabit (görev) saymasına da yol açmaz. Satır aynı yazıda (`TextMatch.isSimilar`) ve görevin yerinde (dikeyde
    /// görev kutusuyla örtüşür) olmalı; konuşan adlı satır hiç alınmaz.
    ///
    /// Yeriyle görev sayılan satır (`isObjectiveRow` ve `opensObjective`; GitHub #1978) ilk okunuşundan, onun yerinde duran
    /// adsız okunuşlar da (`liveRow`) görev ekranda oldukça alınır.
    public func claim(_ reading: Reading, area: TextBox) -> (kept: Reading, claimed: [TextLine]) {
        let shown = tracks.filter(\.settled).map { (text: $0.text, box: $0.box) } + known.map { (text: $0.text, box: $0.box) }
        guard !shown.isEmpty || speechFloor != nil else { return (reading, []) }
        var kept: [TextLine] = [], claimed: [TextLine] = []
        for line in reading.lines {
            guard let box = line.box, SpeakerPrefix.split(line.text) == nil else { kept.append(line); continue }
            let placed = box.placed(in: area)
            let text = TextMatch.normalize(line.text)
            let ours = text.count >= 3 && shown.contains { track in
                Self.samePlace(placed, track.box) && Self.sameObjective(track.text, text)
            } || isObjectiveRow(placed) && !Self.isWrapped(line, in: reading)
                && (liveRow(placed) != nil || Self.opensObjective(line.text))
            if ours { claimed.append(line) } else { kept.append(line) }
        }
        return claimed.isEmpty ? (reading, []) : (Reading(lines: kept), claimed)
    }

    /// Görev sayılan (cümle sonu imsiz) satırları hatırlar; uzun süre görülmeyenleri unutur.
    private mutating func remember(at time: Int) {
        for track in tracks where track.settled && !SubtitleStabilizer.endsSentence(track.source) && !Self.isBare(track.source) {
            if let index = known.firstIndex(where: {
                Self.sameObjective($0.text, track.text) || Self.sameObjective(track.text, $0.text)
            }) {
                if track.text.count > known[index].text.count { known[index].text = track.text }
                known[index].box = track.box
                known[index].lastSeen = time
            } else {
                known.append(Known(text: track.text, box: track.box, lastSeen: time))
            }
        }
        known.removeAll { time - $0.lastSeen > Self.knownMs }
        while known.count > Self.knownCount {
            if let oldest = known.indices.min(by: { known[$0].lastSeen < known[$1].lastSeen }) { known.remove(at: oldest) }
        }
    }

    // MARK: Görevin yeri (#1978)

    /// Seçilen altyazı bloğu (yeri `area`'ya oranla) konuşmanın yerini öğretir: en alttaki satır konuşan adı ya da cümle
    /// sonu imi taşıyorsa alt kenarı. Görev biçimli satır (`opensObjective`) öğretmez.
    ///
    /// GitHub #1978 (Windows beta.135, GTA 6): görev yazısı sabit satır süzgecine (`StickyRows`) girene dek altyazı gibi
    /// çevriliyor, içindeki renkli ad her karede başka okunduğu için her okunuşu yeni altyazı oluyordu ("Wait for" /
    /// "Wait for I" / "Wait for Dr. Merle"; "Go to" / "Go to Catalan Key" / "Cataian Ke."). Üstelik altyazı hattının okuduğu
    /// görev 6 sn boyunca altyazının yankısı sayılıyor (`SubtitleEcho`), görev kutusu da boş kalıyordu. GTA 6 konuşmasının
    /// son satırı hep aynı yükseklikte biter, görev yazısı onun altındaki satırdadır; biçim tek başına yetmez ("Go to hell",
    /// "Follow me" de fiille başlar ve OCR noktayı kaçırabilir). Bu yüzden satır ancak öğrenilen konuşma yerinin altındaysa
    /// ilk okunuşundan görev sayılır; yer öğrenilene dek satır altyazıda kalır. Windows ve Android aynı.
    public mutating func hear(_ reading: Reading, area: TextBox) {
        guard let line = reading.lines.filter({ $0.box != nil }).max(by: { $0.box!.bottom < $1.box!.bottom }),
              let box = line.box?.placed(in: area), SceneText.isCentered(box), !Self.opensObjective(line.text),
              SpeakerPrefix.split(line.text) != nil || SubtitleStabilizer.endsSentence(line.text) else { return }
        let text = TextMatch.normalize(line.text)
        guard text.contains(" ") else { return }
        if let index = heard.firstIndex(where: { $0.text == text }) { heard.remove(at: index) }
        heard.append((text, box.bottom))
        if heard.count > Self.floorCount { heard.removeFirst(heard.count - Self.floorCount) }
    }

    /// Konuşmanın alt sınırı (karede); öğrenilmediyse nil. En alttaki okumalar alınır; örnek çoğaldıkça bir-iki aykırı
    /// okuma (sonu nokta okunan görev kırıntısı) sayılmaz.
    var speechFloor: Double? {
        guard heard.count >= Self.floorMinimum else { return nil }
        return heard.map(\.bottom).sorted(by: >)[heard.count >= Self.floorCount ? 2 : heard.count >= 6 ? 1 : 0]
    }

    /// Kutu (karede) konuşmanın bittiği yerin altında ve ortada: görev satırının yeri.
    func isObjectiveRow(_ box: TextBox) -> Bool {
        guard let floor = speechFloor, SceneText.isCentered(box) else { return false }
        return box.top >= floor - 0.25 * (box.bottom - box.top)
    }

    /// Kutunun yerinde duran, yeriyle görev sayılmış satır (`Track.early`).
    private func liveRow(_ box: TextBox) -> Int? {
        guard isObjectiveRow(box) else { return nil }
        return tracks.firstIndex { $0.early && Self.samePlace(box, $0.box) }
    }

    /// Satırın hemen üstünde (yarım satırdan az boşlukla) başka satır var: konuşmanın sarılan alt satırı olabilir.
    static func isWrapped(_ line: TextLine, in reading: Reading) -> Bool {
        guard let box = line.box else { return false }
        return reading.lines.contains { other in
            guard let above = other.box, above.top < box.top else { return false }
            return box.top - above.bottom < 0.5 * min(box.bottom - box.top, above.bottom - above.top)
                && min(box.right, above.right) > max(box.left, above.left)
        }
    }

    /// Görev satırı ortalıdır; renkli sözcüğü okunmayan yarım okunuşun kutusu yana kaçar ("Wait for", ardından renkli ad).
    /// Kutu ekranın ortasına göre iki yana eşitlenir: bölge satırın tamamını okur.
    static func widened(_ box: TextBox) -> TextBox {
        let left = max(0, min(box.left, 1 - box.right))
        return TextBox(left: left, top: box.top, right: 1 - left, bottom: box.bottom)
    }

    /// Yeriyle görev sayılan satırda ayrıca geçen görev fiilleri (GTA 6 günlüklerinden: "Land near the…", "Rob the bank").
    /// Yer bilinmeden kullanılmaz; genel liste `ScreenTextKind.objectiveVerbs`.
    static let rowVerbs: Set<String> = [
        "accompany", "buy", "change", "choose", "clear", "confront", "dance", "deal", "drop", "escort", "explore", "fly",
        "hold", "insert", "intimidate", "join", "keep", "knock", "land", "loot", "order", "place", "plant", "play", "put",
        "race", "ram", "recover", "regroup", "rob", "secure", "skim", "stash", "use", "walk",
    ]

    /// Satır görev gibi başlıyor: büyük harfle, görev fiiliyle; iki-on sözcük, küçük harf taşıyor; konuşan adı, cümle sonu
    /// ya da yarım cümle imi (, ; - :) yok. Yarım okunuş da ("Wait for", "Get in the") böyledir. Yalnız yeriyle birlikte
    /// (`isObjectiveRow`) görev demektir.
    static func opensObjective(_ raw: String) -> Bool {
        let text = IconText.plain(raw).trimmingCharacters(in: CharacterSet(charactersIn: " •·-–—\"“”‘’"))
        let words = text.split(whereSeparator: \.isWhitespace).map { $0.lowercased() }
        guard (2...10).contains(words.count), text.first?.isUppercase == true, text.contains(where: \.isLowercase),
              !text.contains(":"), !SubtitleStabilizer.endsSentence(raw), let last = raw.trimmingCharacters(in: .whitespaces).last,
              !",;-–—:'\"".contains(last) else { return false }
        return isVerb(words[0]) && !words.dropFirst().allSatisfy { ScreenTextKind.directionWords.contains($0) }
    }

    private static func isVerb(_ word: String) -> Bool {
        ScreenTextKind.objectiveVerbs.contains(word) || rowVerbs.contains(word)
    }

    /// Yeni okunuşun bilinen görev metnine göre durumu: aynısı ya da yarısı/bozuğu, daha tamı, başka görev.
    enum Relation { case known, fuller, other }

    /// Arkasından ad/yer bekleyen sözcükler: satır bunlarla bitiyorsa yarımdır ("Go to the").
    private static let openWords: Set<String> = [
        "a", "an", "and", "at", "for", "from", "her", "his", "into", "near", "of", "the", "their", "to", "with", "your",
    ]
    /// Okunuşun harflerinin bu kadarı öbür metinde karşılık buluyorsa aynı görevdir.
    static let relationShare = 0.65

    /// Metnin karşılaştırılan sözcükleri: OCR'ın karıştırdığı harfler eşitlenir (l/i/1, o/0); baştaki görev fiili,
    /// `openWords` ve üç harften kısa sözcükler sayılmaz.
    private static func content(_ words: [String]) -> [String] {
        words.enumerated().filter { $0.offset > 0 || !foldedVerbs.contains(folded($0.element)) }.map(\.element)
            .filter { $0.count >= 3 && !openWords.contains($0) }.map(folded)
    }

    private static let foldedVerbs = Set(ScreenTextKind.objectiveVerbs.union(rowVerbs).map(folded))

    private static func folded(_ word: String) -> String {
        String(word.map { "i1|".contains($0) ? "l" : $0 == "0" ? "o" : $0 })
    }

    private static func words(_ text: String) -> [String] {
        TextMatch.normalize(IconText.plain(text).replacingOccurrences(of: "'", with: "").replacingOccurrences(of: "’", with: ""))
            .split(separator: " ").map(String.init)
    }

    /// `part`'ın sözcüklerinin (harf ağırlıklı) `whole`'da karşılığı olan payı.
    private static func share(_ part: [String], in whole: [String]) -> Double {
        let total = part.reduce(0) { $0 + $1.count }
        guard total > 0 else { return 0 }
        let found = part.filter { word in
            whole.contains { $0 == word || $0.hasPrefix(word) || word.hasPrefix($0) || TextMatch.isSimilar(word, $0, threshold: 0.6) }
        }
        return Double(found.reduce(0) { $0 + $1.count }) / Double(total)
    }

    static func relation(of read: String, to known: String) -> Relation {
        let a = words(read), b = words(known)
        guard let first = a.first, let second = b.first else { return .other }
        // Sayı değişti ("Collect 2 packages" → "Collect 1 package") ya da fiil değişti: başka görev.
        let digits = (a.filter { $0.allSatisfy(\.isNumber) }, b.filter { $0.allSatisfy(\.isNumber) })
        if !digits.0.isEmpty, !digits.1.isEmpty, digits.0 != digits.1 { return .other }
        if isVerb(first), isVerb(second), !TextMatch.isSimilar(first, second, threshold: 0.6) { return .other }
        let x = content(a), y = content(b)
        let longer = a.joined().count >= b.joined().count + 3
        if x.isEmpty { return y.isEmpty && longer ? .fuller : .known }
        if y.isEmpty { return folded(first) == folded(second) ? .fuller : .other }
        if longer { return share(y, in: x) >= relationShare ? .fuller : .other }
        return share(x, in: y) >= relationShare ? .known : .other
    }

    /// Yalnız fiilden ibaret yarım okunuş ("Wait for", "Wait for I", "Go to the").
    static func isBare(_ text: String) -> Bool {
        let all = words(text).filter { word in word.count >= 2 && folded(word).contains { $0 != "l" } }
        guard all.count >= 2, let last = all.last else { return false }
        return isVerb(all[0]) && openWords.contains(last) && content(all).isEmpty
    }

    /// Görev biçimli ve fiilden sonra adı/yeri okunmuş satır. Görev kutusunda kısa olsa da ("Find Mia", "Go to Cal": sekiz
    /// harften az) gürültü sayılmaz: altyazıdan ayrıldığı için başka yerde de görünmezdi. Windows ve Android aynı.
    static func isNamed(_ text: String) -> Bool { opensObjective(text) && !content(words(text)).isEmpty }

    /// Görev kutusu yeni okunuşla güncellensin mi. `shown`: kutuda çevirisi duran okunuş (sadeleştirilmiş olabilir; kutu
    /// boşsa boş metin), `read`: yeni okunuş (okunduğu gibi). Yalnız fiilden ibaret yarım okunuş gösterilmez; görev
    /// gösterilirken onun yarım ya da başka harflerle okunuşu kutuyu değiştirmez (yeniden çeviri istenmez), daha tam okunuşu
    /// bir kez günceller. Yerine gelen başka görev gösterilir; görevin yerinde okunan başka kırıntı gösterilmez. Windows
    /// (Updates) ve Android (updates) aynı.
    public static func updates(shown: String, read: String) -> Bool {
        if isBare(read) { return false }
        let before = words(shown)
        guard before.count >= 2, isVerb(before[0]) else { return true }
        switch relation(of: read, to: shown) {
        case .known: return false
        case .fuller: return true
        case .other:
            let words = words(read)
            return IconText.plain(read).first(where: \.isLetter)?.isUppercase == true && words.count >= 2 && !content(words).isEmpty
        }
    }

    public mutating func reset() {
        heard.removeAll()
        tracks.removeAll()
        known.removeAll()
        dropped = []
        region = nil
        clearance = nil
    }

    /// İki kutu satır boyunun çeyreğinden az oynamış mı.
    static func near(_ a: TextBox, _ b: TextBox) -> Bool {
        let tolerance = 0.25 * min(a.bottom - a.top, b.bottom - b.top)
        return abs(a.top - b.top) <= tolerance && abs(a.bottom - b.bottom) <= tolerance
            && abs(a.left - b.left) <= tolerance * 2 && abs(a.right - b.right) <= tolerance * 2
    }

    private static func within(_ a: CropRegion, _ b: CropRegion, _ tolerance: Double) -> Bool {
        abs(a.top - b.top) <= tolerance && abs(a.bottom - b.bottom) <= tolerance
            && abs(a.left - b.left) <= tolerance * 2 && abs(a.right - b.right) <= tolerance * 2
    }
}
