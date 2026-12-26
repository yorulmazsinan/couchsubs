// SPDX-License-Identifier: AGPL-3.0-only

package com.couchsubs.mobile.core

import kotlin.math.abs
import kotlin.math.roundToInt

/**
 * GTA 6'nın sol kenardaki bilgi ve ipucu kutusu (#1897, Android beta.135, PS5: dükkâna girince çıkan "Dirt Merchants offers
 * exclusive builds…", "Specialty garages ☆ will be marked…"). Koyu, yarı saydam lacivert kutu hep aynı yerde başlar: sol üst
 * köşesi x 0,0167, y 0,2667; boyu satır sayısına (1-6), eni yazıya göre değişir (gerçek karelerde ve bir saatlik oyun
 * kaydında 34 ayrı kutuda aynı). Oyunun hazır "Help" alanı (y 0,02-0,28) kutunun yalnız üst kenarına değiyor; kutuyu otomatik
 * bulucu buluyor ama dükkânın tabelalarıyla birlikte menü sanıyor, alanlar kutuyu ortasından kesiyor, kesik satırlar
 * atılıyordu ("yazı okunmadı, menü (okunan 3: kenar 3; atılan: «They s-», «offer»)").
 *
 * Kutu kareden, köşesi, düz zemini, dört kenarı ve içindeki açık yazıyla tanınır ([find]; oyuna bakılmaz, köşe çizgisi ve
 * satır adımı yeter: 77 gerçek karede ve 290 başka görüntüde yanlış bulma yok). Bulunan kutu kendi alanıdır ([AREA_ID]):
 * bütün paragraf kutunun içinde tek seferde çevrilir ([lines], [RegionWatcher]), türü yardımdır ([ScreenTextKind.HELP]).
 * Mac/iPhone (InfoBox.swift) ve Windows (InfoBox.cs) aynı; ortak deneme dosyası fixtures/info-box.json.
 */
object InfoBox {
    /** Bulunan kutunun ek alan kimliği ("auto-" önekli: ekran kilidine girer) ve günlükteki adı. */
    const val AREA_ID = "auto-box"
    const val AREA_NAME = "Info box"

    fun isBox(id: String): Boolean = id == AREA_ID

    /** Günlük satırları (kutu belirince ve kalkınca bir kez). */
    internal fun foundLine(r: CropRegion): String =
        "bilgi kutusu bulundu: " + listOf(r.left, r.top, r.right, r.bottom).joinToString(" ") { "%${(it * 100).roundToInt()}" }
    internal const val GONE_LINE = "bilgi kutusu kalktı"

    /** Sol üst köşe (karenin enine ve boyuna oranla), tek satırlık kutunun boyu ve satır adımı (boya oranla). */
    private const val LEFT = 0.01667
    private const val TOP = 0.2667
    private const val ONE_LINE = 0.0448
    internal const val PITCH = 0.0286
    private const val MAX_LINES = 6

    /** Kutunun en az ve en çok eni (kareye oranla). */
    private const val MIN_WIDTH = 0.07
    private const val MAX_RIGHT = 0.36

    /** Zemin: en çok bu parlaklık; bir satırın/sütunun noktaları ortancaya bu kadar yakın. */
    private const val DARKEST = 100
    private const val TOLERANCE = 14
    private const val SMOOTH = 10

    /** Kenarda içerisi dışarıdan ya da çizgiden en az bu kadar ayrılır. */
    private const val EDGE_STEP = 5

    /** Çözücünün sınırlı aralık (16-235) parlaklığı tam aralıkta (Mac/iPhone ve Windows'un gördüğü değer). */
    internal fun full(value: Int): Int = ((value - 16) * 255 / 219).coerceIn(0, 255)

    /** Karede bilgi kutusunun yeri (kareye oranla); yoksa null. [luma]: (x, y) noktasının parlaklığı (0-255, tam aralık). */
    internal fun find(width: Int, height: Int, luma: (Int, Int) -> Int): TextBox? {
        if (height < 480) return null
        val corner = corner(width, height, luma) ?: return null
        val (x, t, ix, ground) = corner
        val w = width.toDouble()
        val h = height.toDouble()
        val d = px(0.0028, height)
        val p = px(0.0048, height)
        val g = px(0.0032, height)
        val step = maxOf(1, height / 540)
        val stub = (ix until x + (MIN_WIDTH * w).roundToInt() step step).toList()
        // Satır sayısı: zemin sütunu kesintisiz, alt kenar en belirgin olan boy.
        var score = -1
        var b = -1
        for (n in 1..MAX_LINES) {
            val bottom = t + ((ONE_LINE + (n - 1) * PITCH) * h).roundToInt()
            if (bottom + g >= height) break
            val ys = (t + p until bottom - p step step).toList()
            if (share(ys) { abs(luma(ix, it) - ground) <= TOLERANCE } < 0.95) break
            val strip = stub.map { luma(it, bottom - g) }
            val middle = median(strip)
            val flat = share(strip) { abs(it - middle) <= SMOOTH }
            val under = edge(bottom, -1, stub, g, height, luma)
            val side = share(ys) { y ->
                val inner = luma(ix, y)
                maxOf(abs(luma(x, y) - inner), abs(luma(maxOf(0, x - d), y) - inner)) >= 8
            }
            val value = (under * 100).roundToInt()
            if (flat >= 0.6 && under >= 0.8 && side >= 0.7 && value > score) {
                score = value
                b = bottom
            }
        }
        if (b < 0) return null
        // Sağ kenar: yazının üstündeki ve altındaki boş şerit nereye kadar düz sürüyor.
        val limit = (MAX_RIGHT * w).toInt()
        fun walk(y: Int): Int {
            var level = ground.toDouble()
            var reach = x
            var misses = 0
            for (cx in ix until limit step step) {
                val value = (luma(cx, y - 1) + luma(cx, y) + luma(cx, y + 1)) / 3.0
                if (abs(value - level) <= SMOOTH) {
                    level += (value - level) * 0.2
                    reach = cx
                    misses = 0
                } else if (++misses > 3) break
            }
            return reach
        }
        val upper = walk(t + p)
        val lower = walk(b - g)
        val narrowest = MIN_WIDTH * w
        var r = if (minOf(upper, lower) - x >= narrowest) minOf(upper, lower) else maxOf(upper, lower)
        if (r - x < narrowest) return null
        val ys = (t + p until b - p step step).toList()
        // Şerit kutunun dışında da düz sürebilir (karanlık sahne): içerideki ilk dik kenar çizgisi kutunun sağıdır.
        for (cx in x + narrowest.toInt()..minOf(r, width - d - 2)) {
            val here = ys.map { luma(cx, it) }
            val before = ys.map { luma(cx - d, it) }
            val m = median(here)
            val n = median(before)
            if (share(here) { abs(it - m) <= TOLERANCE } < 0.9 || share(before) { abs(it - n) <= TOLERANCE } < 0.9) continue
            val up = share(here.indices.toList()) { here[it] - before[it] >= EDGE_STEP }
            val down = share(here.indices.toList()) { before[it] - here[it] >= EDGE_STEP }
            if (maxOf(up, down) >= 0.8) {
                r = cx
                break
            }
        }
        // İçerik: koyu zeminde açık yazı; sol iç boşluk temiz.
        var ink = 0
        var mid = 0
        var count = 0
        var clear = 0
        var margin = 0
        val marginEnd = x + px(0.0125, height)
        for (y in ys) for (cx in ix until r step step) {
            val value = luma(cx, y)
            count++
            if (value >= ground + 90) ink++ else if (value >= ground + 60) mid++
            if (cx < marginEnd) {
                margin++
                if (abs(value - ground) <= TOLERANCE) clear++
            }
        }
        if (count == 0 || margin == 0) return null
        val inked = ink.toDouble() / count
        if (inked < 0.03 || inked > 0.4 || mid.toDouble() / count > 0.12 || clear.toDouble() / margin < 0.9) return null
        return TextBox(x / w, t / h, (r + 1) / w, (b + 1) / h)
    }

    private data class Corner(val x: Int, val top: Int, val inside: Int, val ground: Int)

    /** Kutunun köşesi: koyu zemin ve üst kenar (ucuz ön denetim; çoğu karede burada biter). */
    private fun corner(width: Int, height: Int, luma: (Int, Int) -> Int): Corner? {
        val x = (LEFT * width).roundToInt()
        val t = (TOP * height).roundToInt()
        val p = px(0.0048, height)
        val step = maxOf(1, height / 540)
        val ix = x + px(0.0065, height)
        val ground = median((t + p until t + px(ONE_LINE, height) - p step step).map { luma(ix, it) })
        if (ground > DARKEST) return null
        val stub = (ix until x + (MIN_WIDTH * width).roundToInt() step step).toList()
        return if (edge(t, 1, stub, p, height, luma) >= 0.8) Corner(x, t, ix, ground) else null
    }

    /** Boya oranla verilen uzunluk piksel olarak, en az 1. */
    private fun px(share: Double, height: Int): Int = maxOf(1, (share * height).roundToInt())

    /** [y]'deki yatay kenar: içerisi ([inward] yönünde [depth] ötede) kenardaki çizgiden ya da dışarıdan ayrılan nokta payı. */
    private fun edge(y: Int, inward: Int, xs: List<Int>, depth: Int, height: Int, luma: (Int, Int) -> Int): Double {
        val q = px(0.002, height)
        val out = y - inward * (px(0.0028, height) + q)
        return share(xs) { x ->
            val inner = luma(x, y + inward * depth)
            abs(luma(x, out) - inner) >= EDGE_STEP || (-q..q).any { abs(luma(x, y + it) - inner) >= EDGE_STEP }
        }
    }

    private fun share(items: List<Int>, matches: (Int) -> Boolean): Double =
        if (items.isEmpty()) 0.0 else items.count(matches).toDouble() / items.size

    private fun median(values: List<Int>): Int {
        if (values.isEmpty()) return 255
        val sorted = values.sorted()
        return (sorted[(sorted.size - 1) / 2] + sorted[sorted.size / 2]) / 2
    }

    // MARK: - İzleme

    /**
     * Kutunun izi: art arda iki örnekte aynı yerde bulununca açılır, [HOLD_MS] görülmeyince kapanır. Açık kutunun yeri ancak
     * iki örnekte aynı yeni ölçümle değişir (oynayan sahnede sağ kenar tek örnekte geniş ölçülebiliyor).
     */
    internal class Track {
        var box: TextBox? = null
            private set
        private var pending: TextBox? = null

        /** Kutunun son görüldüğü an ([next]'in zamanı). */
        var seenAt = 0L
            private set

        fun next(found: TextBox?, now: Long): TextBox? {
            val open = box
            if (found == null) {
                pending = null
                if (open != null && (now - seenAt >= HOLD_MS || now < seenAt)) box = null
                return box
            }
            if (open != null && same(open, found)) {
                seenAt = now
                pending = null
                return box
            }
            val last = pending
            if (last != null && same(last, found)) {
                box = TextBox(found.left, found.top, minOf(last.right, found.right), found.bottom)
                pending = null
                seenAt = now
            } else {
                pending = found
                // Boyu aynı, yalnız sağ kenarı başka ölçülen kutu yerinde duruyor.
                if (open != null && abs(open.bottom - found.bottom) <= NEAR) seenAt = now
            }
            return box
        }

        fun reset() {
            box = null
            pending = null
        }

        private fun same(a: TextBox, b: TextBox) = abs(a.right - b.right) <= NEAR && abs(a.bottom - b.bottom) <= NEAR

        companion object {
            const val HOLD_MS = 700L
            private const val NEAR = 0.006
        }
    }

    // MARK: - Okuma

    /** Kutu varken onunla kesişen hazır alan ("Help") o turda okunmaz: kutunun üst satırını kesik okuyordu. */
    internal fun first(areas: List<ExtraArea>): List<ExtraArea> {
        val box = areas.firstOrNull { isBox(it.id) }?.region ?: return areas
        return areas.filter { area ->
            val r = area.region
            !GameAreaPresets.isPreset(area.id) || minOf(r.right, box.right) <= maxOf(r.left, box.left) ||
                minOf(r.bottom, box.bottom) <= maxOf(r.top, box.top)
        }
    }

    /**
     * Kutu ekrandayken menü dışındaki otomatik alanın okumasından (satır kutuları [region]'a oranla) atılanlar: kutunun
     * satırları (kutuyu kendi alanı okur) ve tabelalar. Kutu varken oyun sürüyor: arayüz sözlüğünde olmayan, küçük harfsiz
     * satır dükkânın tabelası ya da ürün etiketidir ("LUBRICANTS", "ZENITH", "COOLANT"). Sağ alttaki tuş çubuğunun yeri
     * ([PROMPT_LEFT], [PROMPT_TOP]) ve bilinen komutlar ("RECENTER L3") kalır.
     */
    internal fun outside(reading: Reading, region: CropRegion, box: CropRegion?): Reading {
        if (box == null) return reading
        val kept = reading.lines.filter { line ->
            val place = line.box?.let { own ->
                (region.left + (own.left + own.right) / 2 * (region.right - region.left)) to
                    (region.top + (own.top + own.bottom) / 2 * (region.bottom - region.top))
            }
            if (place != null) {
                val (x, y) = place
                if (x >= box.left && x <= box.right && y >= box.top && y <= box.bottom) return@filter false
                if (x >= PROMPT_LEFT && y >= PROMPT_TOP) return@filter true
            }
            val plain = IconText.plain(line.text)
            plain.none { it.isLetter() } || plain.any { it.isLowerCase() } || ScreenTextKind.isButtonBarLine(line.text) ||
                UiCommands.translateLabelLoosely(plain) != null
        }
        return if (kept.size == reading.lines.size) reading else Reading(kept)
    }
    private const val PROMPT_LEFT = 0.6
    private const val PROMPT_TOP = 0.75

    /**
     * Kutudan okunan satırlar: aynı sıradaki parçalar soldan sağa birleşir (kalın ilk sözcükler ya da simge satırı
     * bölebiliyor); sırada [FAR_GAP]'ten uzakta kalan parça kutunun dışındaki sahne yazısıdır, atılır. Cümlenin içindeki,
     * başındaki ve sonundaki oyun simgesi (garaj yıldızı, motosiklet, kumanda tuşu) resmiyle korunur
     * ([ButtonIcons.MARKER]): yazı tanıma simgeyi "I", "1", "•" okuyor ya da yerini boş bırakıyor, harf çeviriye girip
     * anlamsız kalıyordu. [frame]: okunan alanın (kutunun) görüntüsü; [region] alanın karedeki yeri.
     */
    internal fun lines(reading: Reading, frame: GrayFrame?, region: CropRegion): List<TextLine> {
        val marked = reading.withButtonIcons().lines
        if (marked.any { it.box == null }) return marked
        // Satır adımı alanın enine oranla (kare 16:9).
        val unit = PITCH * 9 / 16 / maxOf(1e-9, region.right - region.left)
        val rows = mutableListOf<MutableList<TextLine>>()
        for (line in marked.sortedBy { it.box!!.top }) {
            val box = line.box!!
            val row = rows.firstOrNull { row ->
                val other = row[0].box!!
                minOf(other.bottom, box.bottom) - maxOf(other.top, box.top) >= 0.5 * minOf(other.bottom - other.top, box.bottom - box.top)
            }
            if (row != null) row += line else rows += mutableListOf(line)
        }
        return rows.mapNotNull { row ->
            var joined: TextLine? = null
            for (line in row.sortedBy { it.box!!.left }) {
                val all = joined
                if (line.box!!.left - (all?.box?.right ?: (TEXT_MARGIN * unit)) > FAR_GAP * unit) break
                joined = if (all == null) line else {
                    val words = all.words
                    val more = line.words
                    TextLine(all.text + " " + line.text, all.box!!.union(line.box),
                        words = if (words != null && more != null) words + more else null,
                        icons = ((all.icons ?: emptyList()) + (line.icons ?: emptyList())).ifEmpty { null },
                        confidence = listOfNotNull(all.confidence, line.confidence).minOrNull())
                }
            }
            var line = joined ?: return@mapNotNull null
            if (frame != null) line = withIcons(line, frame, unit, PITCH / maxOf(1e-9, region.bottom - region.top) * frame.height)
            line.takeIf { !it.icons.isNullOrEmpty() || it.text.any { c -> c.isLetterOrDigit() } }
        }
    }

    /** Yazının kutudaki sol kenarı (kutunun solundan) ve sırada yan yana iki parçanın en çok aralığı; satır adımına oranla. */
    private const val TEXT_MARGIN = 0.55
    private const val FAR_GAP = 2.4

    /** Kutunun kenar çizgisi simge aramasına girmez. */
    private const val EDGE_MARGIN = 0.3

    /** İki sözcük arasında bu kadar (satır adımına oranla) boşluk varsa arada okunmamış simge aranır (olağan boşluk 0,26). */
    private const val ICON_GAP = 1.1

    /**
     * Simge şeklinin boyu (satır adımına oranla) ve en/boy oranı. Harf ya da rakam okunan yerde şekil büyük harften (0,6)
     * uzun olmalı ([LETTER_MIN]); boşlukta ve noktalama okunan yerde küçük simge de (kalp, yatak) olur ([ICON_MIN]).
     */
    private const val ICON_MIN = 0.4
    private const val LETTER_MIN = 0.64
    private const val ICON_MAX = 1.25
    private const val ICON_SLIM = 0.6
    private const val ICON_WIDE = 1.9

    private fun withIcons(line: TextLine, frame: GrayFrame, unit: Double, pitchPx: Double): TextLine {
        val box = line.box ?: return line
        val words = line.words
        if (words.isNullOrEmpty() || !line.icons.isNullOrEmpty() || pitchPx < 8 || !frame.isValid) return line
        val middle = (box.top + box.bottom) / 2
        val reach = 0.62 * pitchPx / frame.height
        fun slot(left: Double, right: Double, text: String): IconSlot? {
            val place = TextBox(maxOf(0.0, left), maxOf(0.0, middle - reach), minOf(1.0, right), minOf(1.0, middle + reach))
            if (place.right <= place.left) return null
            val (inkWidth, inkHeight) = ButtonIcons.inkSize(frame, place) ?: return null
            val ratio = inkWidth.toDouble() / maxOf(1, inkHeight)
            val least = if (text.any { it.isLetterOrDigit() }) LETTER_MIN else ICON_MIN
            if (inkHeight < least * pitchPx || inkHeight > ICON_MAX * pitchPx || ratio < ICON_SLIM || ratio > ICON_WIDE) return null
            return IconSlot(place, text)
        }
        val tokens = mutableListOf<String>()
        val icons = mutableListOf<IconSlot>()
        fun add(icon: IconSlot, trail: String = "") {
            tokens += ButtonIcons.MARKER.toString() + trail
            icons += icon
        }
        val start = TEXT_MARGIN * unit
        val end = words.last().box.right
        if (words[0].box.left - start >= 0.7 * unit) slot(start - 0.2 * unit, words[0].box.left - 0.08 * unit, "")?.let { add(it) }
        for ((i, word) in words.withIndex()) {
            if (i > 0) {
                val from = words[i - 1].box.right
                if (word.box.left - from >= ICON_GAP * unit) slot(from + 0.08 * unit, word.box.left - 0.08 * unit, "")?.let { add(it) }
            }
            if (isGlyph(word.text)) {
                val from = if (i > 0) words[i - 1].box.right + 0.08 * unit else 0.0
                val to = if (i + 1 < words.size) words[i + 1].box.left - 0.08 * unit else 1.0
                val icon = slot(maxOf(from, word.box.left - 0.7 * unit), minOf(to, word.box.right + 0.7 * unit), word.text)
                if (icon != null) {
                    add(icon, word.text.takeLastWhile { it in TRAIL })
                    continue
                }
            }
            tokens += word.text
        }
        if (tokens.last().first() != ButtonIcons.MARKER) {
            slot(end + 0.08 * unit, minOf(end + 1.6 * unit, 1 - EDGE_MARGIN * unit), "")?.let { add(it) }
        }
        if (icons.isEmpty()) return line
        val whole = icons.fold(box) { all, icon -> TextBox(minOf(all.left, icon.box.left), all.top, maxOf(all.right, icon.box.right), all.bottom) }
        return TextLine(tokens.joinToString(" "), whole, icons = icons, confidence = line.confidence)
    }

    private const val TRAIL = ".,;:!?"

    /**
     * Simgenin okunuşu olabilecek parça: tek karakter ("I", "1", "•"; yazıdaki "&", "+" gibi imler değil), iki rakam ("13":
     * L3) ya da harfle rakamın/imin karıştığı en çok üç karakter ("1y", "(H"). Son sözü resmi söyler ([withIcons]).
     */
    internal fun isGlyph(text: String): Boolean {
        val core = text.trim { it in TRAIL }
        if (core.isEmpty() || core.length > 3) return false
        if (core.length == 1) return core[0] !in "&+-–—/=%$€£#@'\""
        if (core.all { it.isDigit() }) return core.length == 2
        return !core.all { it.isLetter() }
    }

    /** Kutunun bütün satırları tek grup: kalın başlangıç, kısa son satır ya da satır boyu oynaması paragrafı bölmez. */
    internal fun group(lines: List<TextLine>): ScreenTranslation.Group {
        val boxes = lines.mapNotNull { it.box }
        val heights = boxes.map { it.bottom - it.top }.sorted()
        val (texts, icons) = paragraphs(lines)
        return ScreenTranslation.Group(texts, boxes.reduce { a, b -> a.union(b) }, heights[heights.size / 2],
            if (icons.any { it.isNotEmpty() }) icons else null, rows = ScreenTranslation.rows(lines))
    }

    /**
     * Satırlar tek cümle akışıdır; yeni parça yalnız cümle bitince, simgeyle başlayan listede ("(R2) Accelerate" / "(L2)
     * Brake and reverse") ve nokta yerine simgeyle biten cümleden sonra ("This is your house (ev) Brian lets you…") başlar.
     */
    internal fun paragraphs(lines: List<TextLine>): Pair<List<String>, List<List<IconSlot>>> {
        val texts = mutableListOf<MutableList<String>>()
        val icons = mutableListOf<MutableList<IconSlot>>()
        fun upper(token: String?) = token?.firstOrNull()?.isUpperCase() == true && token != "I"
        fun icon(token: String?) = token?.firstOrNull() == ButtonIcons.MARKER
        for (line in lines) {
            val tokens = line.text.split(' ').filter { it.isNotEmpty() }
            val slots = (line.icons ?: emptyList()).iterator()
            for ((i, token) in tokens.withIndex()) {
                val before: List<String> = texts.lastOrNull() ?: emptyList()
                val listed = i == 0 && icon(token) && tokens.size > 1 && upper(tokens[1])
                val closed = i == 0 && SubtitleStabilizer.endsSentence(before.joinToString(" "))
                val ended = icon(before.lastOrNull()) && before.size >= 4 && upper(token)
                if (before.isEmpty() || listed || closed || ended) {
                    texts += mutableListOf<String>()
                    icons += mutableListOf<IconSlot>()
                }
                texts.last() += token
                if (icon(token) && slots.hasNext()) icons.last() += slots.next()
            }
        }
        return texts.map { it.joinToString(" ") } to icons
    }
}
