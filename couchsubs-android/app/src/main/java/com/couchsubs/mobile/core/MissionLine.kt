// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.util.Locale
import kotlin.math.abs

/**
 * Görev/hedef satırı altyazıdan ayrı, kendi yerinde: altyazı hattının altyazı bloğundan çıkardığı satırlardan
 * ([StickyRows.removed]) konuşan adı taşımayan ve en az [SETTLE_MS] ekranda kalan satırlar görevdir. Bölgesi
 * "auto-mission" ek alanı olarak sürekli okunur, çevirisi özgün stilinde kendi yerinde görünür ([RegionWatcher]). Görev
 * yerinde durdukça bölge değişmez: altyazı her değiştiğinde görev kutusu yeniden gönderilmez, yanıp sönmez. Windows
 * (MissionLine.cs) ve Mac/iPhone (MissionLine.swift) aynı kuralları uygular.
 */
class MissionLine(
    /** Oyunun dili İngilizce mi ([OcrNoise.isCrumb]). */
    private val english: Boolean = true,
) {
    companion object {
        const val AREA_ID = "auto-mission"
        /** Satır bu kadar ekranda kalınca görev sayılır. */
        const val SETTLE_MS = 3000L
        /** Bu kadar görülmeyen satır ekrandan kalkmış sayılır. */
        const val FORGET_MS = 1500L
        /**
         * Görev sayılmış (kendi kutusunda gösterilen) satır ancak bu kadar görülmezse kalkar (histerezis): tek okumada ya da
         * kamera geçişinde kaçan görev satırının kutusu kalkıp gelmez (Sinan Bey, GTA 6 beta.105; Mac/iPhone ve Windows aynı).
         */
        const val HOLD_MS = 4000L
        /**
         * Görev çevirisinin kutusu: koyu kehribar zemin, beyaz yazı. Kullanıcı bildirimi (beta.100): görev yazısının
         * Türkçesi altyazıyla ve öbür ekran yazılarıyla aynı görünüyor, hangisinin görev olduğu anlaşılmıyordu. TV ve
         * önizlemeler bu zemini öğenin yüzeyinden çizer (Mac/iPhone: MissionLine.style, Windows: MissionLine.Style).
         */
        val STYLE = TextSurface("#7A4E00", "#FFFFFF")
        /** Görev çevirisinin başındaki hedef imi (yaygın yazı tiplerinde bulunan dolu üçgen; emoji değildir). */
        const val MARKER = "\u25BA "

        /**
         * Satır (kutusu karede) görev olabilir mi. Görev satırı ortadadır ve sözcüklerden oluşur; ekranın bir yanındaki HUD
         * yazısı ([ScreenNotices.isNotice]: GTA 6'da arama kartının yanındaki küçük yazı) ya da okuma kırıntısı
         * ([OcrNoise.isCrumb]) görev sayılıp kendi yerinde çevrilmez. Kullanıcı bildirimi (GitHub #882, GTA 6): telefon
         * araması sürerken arama kartının yanında "kulaklı ar." diye küçük bir çeviri kutusu çıkıyordu.
         */
        fun isCandidate(text: String, box: TextBox, english: Boolean = true) =
            !ScreenNotices.isNotice(box) && !OcrNoise.isCrumb(text, english)

        /** Hatırlanan görev bu kadar görülmezse unutulur (on dakika). */
        const val KNOWN_MS = 600_000L
        /** En çok bu kadar görev hatırlanır (en eskisi düşer). */
        const val KNOWN_COUNT = 8
        /**
         * Görevin yarım okunuşu ("Fitld a way into the"): görev metninin başıyla bu benzerlikte ve en az yarısı kadar
         * uzunsa aynı satır sayılır.
         */
        const val PART_SIMILARITY = 0.8
        /** Yarım okunuş en az bu kadar karakter taşımalı. */
        const val PART_MIN_LENGTH = 8

        /** Okunan satır görev metninin kendisi ya da yarım (baştan) okunuşu mu (sadeleştirilmiş metinler). */
        internal fun sameObjective(objective: String, text: String): Boolean {
            if (TextMatch.isSimilar(objective, text)) return true
            if (text.length < PART_MIN_LENGTH || text.length >= objective.length || 2 * text.length < objective.length) return false
            return TextMatch.isSimilar(objective.substring(0, text.length), text, PART_SIMILARITY)
        }

        /** Satır (kutusu karede) görevin yerinde mi: dikeyde en az yarı yüksekliği kadar örtüşür. */
        private fun samePlace(placed: TextBox, box: TextBox): Boolean {
            val height = minOf(placed.bottom - placed.top, box.bottom - box.top)
            val overlap = minOf(placed.bottom, box.bottom) - maxOf(placed.top, box.top)
            return overlap >= 0.5 * height
        }

        /** İki kutu satır boyunun çeyreğinden az oynamış mı. */
        internal fun near(a: TextBox, b: TextBox): Boolean {
            val tolerance = 0.25 * minOf(a.bottom - a.top, b.bottom - b.top)
            return abs(a.top - b.top) <= tolerance && abs(a.bottom - b.bottom) <= tolerance &&
                abs(a.left - b.left) <= tolerance * 2 && abs(a.right - b.right) <= tolerance * 2
        }

        private fun within(a: CropRegion, b: CropRegion, tolerance: Double) =
            abs(a.top - b.top) <= tolerance && abs(a.bottom - b.bottom) <= tolerance &&
                abs(a.left - b.left) <= tolerance * 2 && abs(a.right - b.right) <= tolerance * 2

        // Görevin yeri (#1978)

        /** Konuşmanın yeri en az bu kadar ayrı satırdan öğrenilir; öğrenilene dek satır yeriyle görev sayılmaz. */
        const val FLOOR_MINIMUM = 3
        /** Son bu kadar konuşma satırına bakılır. */
        const val FLOOR_COUNT = 12

        /** Satırın hemen üstünde (yarım satırdan az boşlukla) başka satır var: konuşmanın sarılan alt satırı olabilir. */
        internal fun isWrapped(line: TextLine, reading: Reading): Boolean {
            val box = line.box ?: return false
            return reading.lines.any { other ->
                val above = other.box
                above != null && above.top < box.top &&
                    box.top - above.bottom < 0.5 * minOf(box.bottom - box.top, above.bottom - above.top) &&
                    minOf(box.right, above.right) > maxOf(box.left, above.left)
            }
        }

        /**
         * Görev satırı ortalıdır; renkli sözcüğü okunmayan yarım okunuşun kutusu yana kaçar ("Wait for", ardından renkli ad).
         * Kutu ekranın ortasına göre iki yana eşitlenir: bölge satırın tamamını okur.
         */
        internal fun widened(box: TextBox): TextBox {
            val left = maxOf(0.0, minOf(box.left, 1 - box.right))
            return TextBox(left, box.top, 1 - left, box.bottom)
        }

        /**
         * Yeriyle görev sayılan satırda ayrıca geçen görev fiilleri (GTA 6 günlüklerinden: "Land near the…", "Rob the bank").
         * Yer bilinmeden kullanılmaz; genel liste [ScreenTextKind.OBJECTIVE_VERBS].
         */
        private val ROW_VERBS = setOf(
            "accompany", "buy", "change", "choose", "clear", "confront", "dance", "deal", "drop", "escort", "explore", "fly",
            "hold", "insert", "intimidate", "join", "keep", "knock", "land", "loot", "order", "place", "plant", "play", "put",
            "race", "ram", "recover", "regroup", "rob", "secure", "skim", "stash", "use", "walk",
        )

        /**
         * Satır görev gibi başlıyor: büyük harfle, görev fiiliyle; iki-on sözcük, küçük harf taşıyor; konuşan adı, cümle sonu
         * ya da yarım cümle imi (, ; - :) yok. Yarım okunuş da ("Wait for", "Get in the") böyledir. Yalnız yeriyle birlikte
         * ([isObjectiveRow]) görev demektir.
         */
        internal fun opensObjective(raw: String): Boolean {
            val text = IconText.plain(raw).trim { it in " •·-–—\"“”‘’" }
            val words = text.split(WHITESPACE).filter { it.isNotEmpty() }.map { it.lowercase(Locale.ROOT) }
            if (words.size !in 2..10 || !text.first().isUpperCase() || text.none { it.isLowerCase() } || ':' in text ||
                SubtitleStabilizer.endsSentence(raw) || raw.trim().last() in ",;-–—:'\"") return false
            return isVerb(words[0]) && !words.drop(1).all { it in ScreenTextKind.DIRECTION_WORDS }
        }

        private val WHITESPACE = Regex("\\s+")

        private fun isVerb(word: String) = word in ScreenTextKind.OBJECTIVE_VERBS || word in ROW_VERBS

        /** Arkasından ad/yer bekleyen sözcükler: satır bunlarla bitiyorsa yarımdır ("Go to the"). */
        private val OPEN_WORDS = setOf(
            "a", "an", "and", "at", "for", "from", "her", "his", "into", "near", "of", "the", "their", "to", "with", "your",
        )

        /** Okunuşun harflerinin bu kadarı öbür metinde karşılık buluyorsa aynı görevdir. */
        internal const val RELATION_SHARE = 0.65

        private fun folded(word: String) =
            word.map { if (it == 'i' || it == '1' || it == '|') 'l' else if (it == '0') 'o' else it }.joinToString("")

        private val FOLDED_VERBS = (ScreenTextKind.OBJECTIVE_VERBS + ROW_VERBS).map(::folded).toSet()

        /**
         * Metnin karşılaştırılan sözcükleri: OCR'ın karıştırdığı harfler eşitlenir (l/i/1, o/0); baştaki görev fiili,
         * [OPEN_WORDS] ve üç harften kısa sözcükler sayılmaz.
         */
        private fun content(words: List<String>) =
            words.filterIndexed { index, word -> index > 0 || folded(word) !in FOLDED_VERBS }
                .filter { it.length >= 3 && it !in OPEN_WORDS }.map(::folded)

        private fun words(text: String) =
            TextMatch.normalize(IconText.plain(text).replace("'", "").replace("’", "")).split(' ').filter { it.isNotEmpty() }

        /** [part]'ın sözcüklerinin (harf ağırlıklı) [whole]'da karşılığı olan payı. */
        private fun share(part: List<String>, whole: List<String>): Double {
            val total = part.sumOf { it.length }
            if (total == 0) return 0.0
            val found = part.filter { word ->
                whole.any { it.startsWith(word) || word.startsWith(it) || TextMatch.isSimilar(word, it, 0.6) }
            }
            return found.sumOf { it.length }.toDouble() / total
        }

        internal fun relation(read: String, known: String): Relation {
            val a = words(read)
            val b = words(known)
            if (a.isEmpty() || b.isEmpty()) return Relation.OTHER
            // Sayı değişti ("Collect 2 packages" → "Collect 1 package") ya da fiil değişti: başka görev.
            val digits = a.filter { word -> word.all { it.isDigit() } }
            val before = b.filter { word -> word.all { it.isDigit() } }
            if (digits.isNotEmpty() && before.isNotEmpty() && digits != before) return Relation.OTHER
            if (isVerb(a[0]) && isVerb(b[0]) && !TextMatch.isSimilar(a[0], b[0], 0.6)) return Relation.OTHER
            val x = content(a)
            val y = content(b)
            val longer = a.sumOf { it.length } >= b.sumOf { it.length } + 3
            if (x.isEmpty()) return if (y.isEmpty() && longer) Relation.FULLER else Relation.KNOWN
            if (y.isEmpty()) return if (folded(a[0]) == folded(b[0])) Relation.FULLER else Relation.OTHER
            if (longer) return if (share(y, x) >= RELATION_SHARE) Relation.FULLER else Relation.OTHER
            return if (share(x, y) >= RELATION_SHARE) Relation.KNOWN else Relation.OTHER
        }

        /** Yalnız fiilden ibaret yarım okunuş ("Wait for", "Wait for I", "Go to the"). */
        internal fun isBare(text: String): Boolean {
            val all = words(text).filter { word -> word.length >= 2 && folded(word).any { it != 'l' } }
            return all.size >= 2 && isVerb(all[0]) && all.last() in OPEN_WORDS && content(all).isEmpty()
        }

        /**
         * Görev biçimli ve fiilden sonra adı/yeri okunmuş satır. Görev kutusunda kısa olsa da ("Find Mia", "Go to Cal": sekiz
         * harften az) gürültü sayılmaz: altyazıdan ayrıldığı için başka yerde de görünmezdi. Mac/iPhone ve Windows aynı.
         */
        internal fun isNamed(text: String): Boolean = opensObjective(text) && content(words(text)).isNotEmpty()

        /**
         * Görev kutusu yeni okunuşla güncellensin mi. [shown]: kutuda çevirisi duran okunuş (sadeleştirilmiş olabilir; kutu
         * boşsa boş metin), [read]: yeni okunuş (okunduğu gibi). Yalnız fiilden ibaret yarım okunuş gösterilmez; görev
         * gösterilirken onun yarım ya da başka harflerle okunuşu kutuyu değiştirmez (yeniden çeviri istenmez), daha tam okunuşu
         * bir kez günceller. Yerine gelen başka görev gösterilir; görevin yerinde okunan başka kırıntı gösterilmez. Mac/iPhone
         * (updates) ve Windows (Updates) aynı.
         */
        fun updates(shown: String, read: String): Boolean {
            if (isBare(read)) return false
            val before = words(shown)
            if (before.size < 2 || !isVerb(before[0])) return true
            val relation = relation(read, shown)
            if (relation != Relation.OTHER) return relation == Relation.FULLER
            val words = words(read)
            return IconText.plain(read).firstOrNull { it.isLetter() }?.isUpperCase() == true && words.size >= 2 &&
                content(words).isNotEmpty()
        }
    }

    /** Yeni okunuşun bilinen görev metnine göre durumu: aynısı ya da yarısı/bozuğu, daha tamı, başka görev. */
    internal enum class Relation { KNOWN, FULLER, OTHER }

    /**
     * [settled]: görev sayıldı ([SETTLE_MS] doldu); [HOLD_MS] histerezisi ve [claim] uygulanır. [early]: yeriyle görev sayıldı
     * ([isObjectiveRow]), konuşmanın altındaki satırda duruyor; satırın öbür okunuşları onundur.
     */
    private class Track(var text: String, var source: String, val since: Long, var lastSeen: Long, var box: TextBox,
                        var settled: Boolean = false, var early: Boolean = false)

    private val tracks = mutableListOf<Track>()

    /** Konuşmanın alt kenarı (karede; en yenisi sonda) ve satırı: [hear] öğretir, [speechFloor] kullanır. */
    private val heard = mutableListOf<Pair<String, Double>>()

    /**
     * Seçilen altyazı bloğu (yeri [area]'ya oranla) konuşmanın yerini öğretir: en alttaki satır konuşan adı ya da cümle sonu
     * imi taşıyorsa alt kenarı. Görev biçimli satır ([opensObjective]) öğretmez.
     *
     * GitHub #1978 (Windows beta.135, GTA 6): görev yazısı sabit satır süzgecine ([StickyRows]) girene dek altyazı gibi
     * çevriliyor, içindeki renkli ad her karede başka okunduğu için her okunuşu yeni altyazı oluyordu ("Wait for" / "Wait for
     * I" / "Wait for Dr. Merle"; "Go to" / "Go to Catalan Key" / "Cataian Ke."). Üstelik altyazı hattının okuduğu görev 6 sn
     * boyunca altyazının yankısı sayılıyor ([SubtitleEcho]), görev kutusu da boş kalıyordu. GTA 6 konuşmasının son satırı hep
     * aynı yükseklikte biter, görev yazısı onun altındaki satırdadır; biçim tek başına yetmez ("Go to hell", "Follow me" de
     * fiille başlar ve OCR noktayı kaçırabilir). Bu yüzden satır ancak öğrenilen konuşma yerinin altındaysa ilk okunuşundan
     * görev sayılır; yer öğrenilene dek satır altyazıda kalır. Mac/iPhone (hear) ve Windows (Hear) aynı.
     */
    fun hear(reading: Reading, area: TextBox) {
        val line = reading.lines.filter { it.box != null }.maxByOrNull { it.box!!.bottom } ?: return
        val box = line.box!!.placedIn(area)
        if (!SceneText.isCentered(box) || opensObjective(line.text)) return
        if (SpeakerPrefix.split(line.text) == null && !SubtitleStabilizer.endsSentence(line.text)) return
        val text = TextMatch.normalize(line.text)
        if (' ' !in text) return
        heard.removeAll { it.first == text }
        heard.add(text to box.bottom)
        while (heard.size > FLOOR_COUNT) heard.removeAt(0)
    }

    /**
     * Konuşmanın alt sınırı (karede); öğrenilmediyse null. En alttaki okumalar alınır; örnek çoğaldıkça bir-iki aykırı okuma
     * (sonu nokta okunan görev kırıntısı) sayılmaz.
     */
    internal val speechFloor: Double?
        get() = if (heard.size < FLOOR_MINIMUM) null
            else heard.map { it.second }.sortedDescending()[if (heard.size >= FLOOR_COUNT) 2 else if (heard.size >= 6) 1 else 0]

    /** Kutu (karede) konuşmanın bittiği yerin altında ve ortada: görev satırının yeri. */
    internal fun isObjectiveRow(box: TextBox): Boolean {
        val floor = speechFloor ?: return false
        return SceneText.isCentered(box) && box.top >= floor - 0.25 * (box.bottom - box.top)
    }

    /** Kutunun yerinde duran, yeriyle görev sayılmış satır ([Track.early]). */
    private fun liveRow(box: TextBox): Track? =
        if (isObjectiveRow(box)) tracks.firstOrNull { it.early && samePlace(box, it.box) } else null

    /**
     * Görev sayılmış satırlar ekrandan kalktıktan sonra da hatırlanır (en çok [KNOWN_COUNT], son görülmeden [KNOWN_MS]).
     * GitHub #1735 (Windows beta.123–125, GTA 6): görev yazısı ("Find a way into the bunker") karanlık sahnede okumadan
     * kaçıp geri geldikçe, duraklatma menüsünden ya da konuşmadan sonra yeniden belirdikçe görev kutusu [HOLD_MS] sonra
     * unutuluyor, satır her dönüşünde yeniden altyazı olarak gösteriliyordu (9 dakikada 26 kez). Hatırlanan görev aynı
     * yerde (dikeyde) yeniden okununca altyazı olmaz ([claim]), beklemeden görev kutusunda gösterilir ([observe]). Cümle
     * sonu imiyle biten satır (konuşma) hatırlanmaz. Windows (MissionLine.cs) ve Mac/iPhone (MissionLine.swift) aynı.
     */
    private class Known(var text: String, var box: TextBox, var lastSeen: Long)

    private val known = mutableListOf<Known>()

    /** Görevin karedeki bölgesi; görev yoksa null. */
    var region: CropRegion? = null
        private set

    /**
     * Ekranda duran görev satırlarının karedeki yeri ([SETTLE_MS] dolmadan da): TV ve OBS sayfası altyazı kutusunu bunun
     * üstüne taşır, kutu oyundaki görev satırını örtmez. Kullanıcı bildirimi (X, beta.100–104, GTA 6): "Örtsün"de iki
     * satırlık Türkçe İngilizce satırın ortasına göre büyüyor, alttaki görev satırının ("Get in the speedboat") üst yarısını
     * kapatıyordu. Okuma kutusunun küçük oynaması değer değiştirmez. Mac/iPhone ve Windows aynı.
     */
    var clearance: TextBox? = null
        private set

    /**
     * Son [observe]'da görev sayılmadan ([SETTLE_MS] dolmadan) ekrandan kalkan satırlar, özgün metinleriyle: altyazıdan da
     * çıkarıldıkları için hiç çevrilmediler; altyazı günlüğüne bir kez yazılır (Mac/iPhone ve Windows aynı).
     */
    var dropped: List<String> = emptyList()
        private set

    /** Altyazı bloğundan çıkarılan satırlar (yeri [area]'ya oranla). Görev bölgesi değiştiyse true. */
    fun observe(removed: List<TextLine>, area: TextBox, time: Long): Boolean {
        for (line in removed) {
            val box = line.box ?: continue
            if (SpeakerPrefix.split(line.text) != null) continue
            val text = TextMatch.normalize(line.text)
            if (text.length < 3) continue
            val placed = box.placedIn(area)
            val early = isObjectiveRow(placed) && opensObjective(line.text)
            // Aynı satırdaki görevin başka okunuşu (yarım, bozuk) ya da yerine gelen yeni görev (#1978).
            val row = liveRow(placed) ?: if (early) {
                tracks.firstOrNull { samePlace(placed, it.box) && relation(line.text, it.source) != Relation.OTHER }
            } else null
            // Konuşmanın altında, görev fiiliyle başlayan imsiz satır: beklemeden görev.
            val fresh = { Track(text, line.text, time, time, widened(placed), settled = true, early = true) }
            if (row != null) {
                val relation = relation(line.text, row.source)
                if (relation == Relation.OTHER && early) {
                    tracks[tracks.indexOf(row)] = fresh()
                    continue
                }
                row.lastSeen = time
                row.settled = true
                row.early = true
                if (relation == Relation.OTHER) continue
                row.box = row.box.union(widened(placed))
                if (relation == Relation.FULLER) {
                    row.text = text
                    row.source = line.text
                }
                continue
            }
            if (early) {
                tracks.add(fresh())
                continue
            }
            if (!isCandidate(line.text, placed, english)) continue
            val track = tracks.firstOrNull { sameObjective(it.text, text) }
            if (track != null) {
                track.lastSeen = time
                track.box = placed
            } else {
                // Hatırlanan görev geri geldi: beklemeden görev kutusunda.
                val recalled = known.any { samePlace(placed, it.box) && sameObjective(it.text, text) }
                tracks.add(Track(text, line.text, time, time, placed, settled = recalled))
            }
        }
        dropped = tracks.filter { !it.settled && time - it.lastSeen > FORGET_MS && it.lastSeen - it.since < SETTLE_MS }
            .map { it.source }
        tracks.removeAll { time - it.lastSeen > (if (it.settled) HOLD_MS else FORGET_MS) }
        for (track in tracks) if (time - track.since >= SETTLE_MS) track.settled = true
        remember(time)
        // Yeriyle bilinen görev varken bölge yalnız onundur: sabit satır sanılan konuşma satırı ("importing it was the only
        // way…") bölgeye katılınca görev kutusunda konuşmanın kırıntısı ("on.") çevriliyordu (#1978).
        val rows = if (tracks.any { it.early }) tracks.filter { it.early } else tracks
        val shown = rows.firstOrNull()?.let { first -> rows.drop(1).fold(first.box) { total, track -> total.union(track.box) } }
        val current = clearance
        if (shown == null || current == null || !near(shown, current)) clearance = shown
        val settled = rows.filter { it.settled }
        var next: CropRegion? = null
        if (settled.isNotEmpty()) {
            val union = settled.drop(1).fold(settled[0].box) { total, track -> total.union(track.box) }
            val line = settled.minOf { it.box.bottom - it.box.top }
            var candidate = CropRegion(
                top = maxOf(0.0, union.top - 0.35 * line), bottom = minOf(1.0, union.bottom + 0.35 * line),
                left = maxOf(0.0, union.left - 0.01), right = minOf(1.0, union.right + 0.01),
            )
            // Okuma kutusunun küçük oynaması bölgeyi değiştirmez (bölge değişirse görev yeniden okunur).
            region?.let { current -> if (within(candidate, current, line * 0.5)) candidate = current }
            next = candidate
        }
        if (next == region) return false
        region = next
        return true
    }

    /**
     * Görev sayılmış satırın okumadaki yeni okunuşları okumadan çıkarılır (first) ve görev satırı olarak [observe]a verilir
     * (second): görev tek başına kaldığında ya da ıskadan sonra döndüğünde altyazı kutusunda çevrilmez, sabit satır süzgeci de
     * konuşmayı görev saymaz. Aynı yazı ([TextMatch.isSimilar]), görevin yerinde (dikeyde örtüşür); konuşan adlı satır
     * alınmaz (Mac/iPhone: MissionLine.claim, Windows aynı). Yeriyle görev sayılan satır ([isObjectiveRow] ve
     * [opensObjective]; GitHub #1978) ilk okunuşundan, onun yerinde duran adsız okunuşlar da ([liveRow]) görev ekranda oldukça
     * alınır.
     */
    fun claim(reading: Reading, area: TextBox): Pair<Reading, List<TextLine>> {
        val shown = tracks.filter { it.settled }.map { it.text to it.box } + known.map { it.text to it.box }
        if (shown.isEmpty() && speechFloor == null) return reading to emptyList()
        val kept = mutableListOf<TextLine>()
        val claimed = mutableListOf<TextLine>()
        for (line in reading.lines) {
            val box = line.box
            if (box == null || SpeakerPrefix.split(line.text) != null) { kept.add(line); continue }
            val placed = box.placedIn(area)
            val text = TextMatch.normalize(line.text)
            val ours = text.length >= 3 && shown.any { (objective, place) ->
                samePlace(placed, place) && sameObjective(objective, text)
            } || isObjectiveRow(placed) && !isWrapped(line, reading) && (liveRow(placed) != null || opensObjective(line.text))
            if (ours) claimed.add(line) else kept.add(line)
        }
        return if (claimed.isEmpty()) reading to emptyList() else Reading(kept) to claimed
    }

    /** Görev sayılan (cümle sonu imsiz) satırları hatırlar; uzun süre görülmeyenleri unutur. */
    private fun remember(time: Long) {
        for (track in tracks) {
            if (!track.settled || SubtitleStabilizer.endsSentence(track.source) || isBare(track.source)) continue
            val hit = known.firstOrNull { sameObjective(it.text, track.text) || sameObjective(track.text, it.text) }
            if (hit == null) {
                known.add(Known(track.text, track.box, time))
            } else {
                if (track.text.length > hit.text.length) hit.text = track.text
                hit.box = track.box
                hit.lastSeen = time
            }
        }
        known.removeAll { time - it.lastSeen > KNOWN_MS }
        while (known.size > KNOWN_COUNT) known.remove(known.minBy { it.lastSeen })
    }

    fun reset() {
        heard.clear()
        tracks.clear()
        known.clear()
        dropped = emptyList()
        region = null
        clearance = null
    }
}
