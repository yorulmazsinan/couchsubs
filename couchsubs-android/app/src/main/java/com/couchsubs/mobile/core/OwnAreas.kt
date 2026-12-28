// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.util.Locale

/**
 * Kullanıcının kendi ek alanının kenarını aşan yazı (CS-HHF85X, CS-226Y95). Kendi alan ("Bildirim") bir görev kartının
 * ortasından geçince kart ikiye bölünüyordu: kendi alan içinde kalan parçayı kenarından kesik ("a store in Rockridge, bu /
 * which one."), otomatik ekran yazısı yalnız dışında kalan parçayı okuyor, iki yarım çeviri üst üste çiziliyordu. Artık böyle
 * yazıyı otomatik alan bütün olarak okur ([ScreenTextDetector]), kendi alan o sırada yalnız o yazıyı bırakır ([OwnAreaYield]);
 * alanın içindeki başka yazı kendi alanda kalır. Yazı alanın tamamen içindeyse yalnız kendi alan okur. Mac/iPhone
 * (OwnAreas.swift) ve Windows (OwnAreas.cs) aynı kural ve eşikler.
 */
object OwnAreas {
    /**
     * Aynı satırın parçaları arasında en çok bu kadar satır boyu boşluk; boyları en çok [HEIGHT_RATIO] kat farklı (haritanın iri
     * "124 ft" yazısı yanındaki kartın satırı değildir).
     */
    internal const val SIDE_GAP = 1.5
    internal const val HEIGHT_RATIO = 1.6
    /** Alt alta satırlar arasında en çok bu kadar satır boyu boşluk ve dar olanın en az bu kadarı yan yana örtüşür. */
    internal const val ROW_GAP = 1.2
    internal const val COLUMN_SHARE = 0.2
    /**
     * Satır alanın kenarını bu kadar satır boyundan az aşıyorsa içinde sayılır; yazı zaten bütün okunuyorsa (held) daha dar pay
     * aranır (sınırdaki yazı iki okuyucu arasında gidip gelmesin).
     */
    internal const val SLACK = 0.5
    internal const val HELD_SLACK = 0.2
    internal const val ASPECT = 16.0 / 9
    internal const val BOX_MARGIN = 0.01

    /** Kullanıcının kendi ek alanı: otomatik bulunmamış, hazır alan, görev satırı, kenar bildirimi ve bilgi kutusu değil. */
    fun isOwn(area: ExtraArea): Boolean = RegionWatcher.isOwnArea(area)

    /** Oturum başındaki günlük satırı: "ek alanlar: Bildirim x 0,07-0,31 y 0,19-0,45; …"; kendi alan yoksa null. */
    fun summary(areas: List<ExtraArea>): String? {
        fun f(value: Double) = String.format(Locale.ROOT, "%.2f", value).replace('.', ',')
        val own = areas.filter(::isOwn).map {
            "${it.name} x ${f(it.region.left)}-${f(it.region.right)} y ${f(it.region.top)}-${f(it.region.bottom)}"
        }
        return if (own.isEmpty()) null else "ek alanlar: " + own.joinToString("; ")
    }

    internal fun yieldLine(name: String) = "ek alan $name: yazı alanın kenarını aşıyor, bütünü ekran yazısı okuyor"

    internal fun backLine(name: String) = "ek alan $name: kenarı aşan yazı kalktı, alanı yeniden kendisi okuyor"

    /** [cut]: bir alanın kenarını aşan yazıların, [inside]: bir alanın tamamen içindeki yazıların satırları. */
    internal data class Parts(val cut: List<Int>, val inside: List<Int>)

    /**
     * Satırlar (kareye oranla) kendi alanlara göre: bir alanın kenarını aşan yazının (kart, paragraf, liste) bütün satırları ve
     * bir alanın tamamen içindeki yazının satırları. Kalan satırlar alanların dışındadır ya da okuyan alanın kendisinde de
     * kesiktir ([clipped]: okuyan alanın kenarında kesilen satırlar; öyle yazı bütün okunmuş sayılmaz).
     */
    internal fun split(boxes: List<TextBox?>, owns: List<CropRegion>, clipped: Set<Int> = emptySet(), held: Boolean = false): Parts {
        if (owns.isEmpty()) return Parts(emptyList(), emptyList())
        val cut = mutableListOf<Int>()
        val inside = mutableListOf<Int>()
        for (text in texts(boxes)) {
            if (text.any { it in clipped }) continue
            val lines = text.map { boxes[it]!! }
            if (owns.any { own -> lines.all { holds(own, it, held) } }) inside.addAll(text)
            else if (owns.any { own -> lines.any { reaches(own, it, held) } }) cut.addAll(text)
        }
        return Parts(cut.sorted(), inside.sorted())
    }

    /** Bilgi kutusunun ([InfoBox]) yazısı kendi alanın tamamen içinde: kutunun kenarında en az [BOX_MARGIN] boş pay vardır. */
    internal fun holdsBox(own: CropRegion, box: CropRegion): Boolean {
        val x = BOX_MARGIN / ASPECT
        return own.left <= box.left + x && own.right >= box.right - x && own.top <= box.top + BOX_MARGIN && own.bottom >= box.bottom - BOX_MARGIN
    }

    /** Satırın en az yarısı kutulardan birinin içinde. */
    internal fun covers(boxes: List<TextBox>, line: TextBox): Boolean {
        val size = maxOf(1e-9, (line.right - line.left) * (line.bottom - line.top))
        return boxes.any { box ->
            val w = minOf(box.right, line.right) - maxOf(box.left, line.left)
            val h = minOf(box.bottom, line.bottom) - maxOf(box.top, line.top)
            w > 0 && h > 0 && w * h >= 0.5 * size
        }
    }

    /** Aynı yazının satırları: yan yana parçalar ve alt alta satırlar. */
    private fun texts(boxes: List<TextBox?>): List<List<Int>> {
        val left = boxes.indices.filter { boxes[it] != null }.toMutableList()
        val result = mutableListOf<List<Int>>()
        while (left.isNotEmpty()) {
            val text = mutableListOf(left.removeAt(0))
            var at = 0
            while (at < text.size) {
                val line = boxes[text[at++]]!!
                val near = left.filter { together(line, boxes[it]!!) }
                text.addAll(near)
                left.removeAll(near)
            }
            result.add(text)
        }
        return result
    }

    private fun together(a: TextBox, b: TextBox): Boolean {
        val ha = a.bottom - a.top
        val hb = b.bottom - b.top
        val low = minOf(ha, hb)
        val high = maxOf(ha, hb)
        val v = minOf(a.bottom, b.bottom) - maxOf(a.top, b.top)
        val w = minOf(a.right, b.right) - maxOf(a.left, b.left)
        if (v >= 0.5 * low) return high <= HEIGHT_RATIO * low && -w * ASPECT <= SIDE_GAP * high
        return -v <= ROW_GAP * high && w > 0 && w >= COLUMN_SHARE * minOf(a.right - a.left, b.right - b.left)
    }

    private fun pad(line: TextBox, held: Boolean) = (if (held) HELD_SLACK else SLACK) * (line.bottom - line.top)

    private fun holds(own: CropRegion, line: TextBox, held: Boolean): Boolean {
        val y = pad(line, held)
        val x = y / ASPECT
        return line.left >= own.left - x && line.right <= own.right + x && line.top >= own.top - y && line.bottom <= own.bottom + y
    }

    private fun reaches(own: CropRegion, line: TextBox, held: Boolean): Boolean {
        val y = pad(line, held)
        val x = y / ASPECT
        return line.right > own.left + x && line.left < own.right - x && line.bottom > own.top + y && line.top < own.bottom - y
    }
}

/**
 * Kendi ek alanın kenarını aşan ve otomatik alanın GERÇEKTEN okuduğu yazılar (#1717 dersi: kimsenin okumadığı yazı olmasın).
 * Yazı çizilene dek kendi alan en çok [WAIT_MS] bekler (varsa kesik kutusu yerinde kalır), çizilince kendi alan onu bırakır;
 * otomatik alan yazıyı reddederse kendi alan hemen, yazı kaybolursa [HOLD_MS] sonra yeniden okur. İş parçacığı güvenlidir
 * ([RegionWatcher.reset] başka iş parçacığından gelir). Mac/iPhone ve Windows aynı.
 */
internal class OwnAreaYield {
    private class Claim(val since: Long) {
        /** Bütün okunan yazının blokları (kareye oranla) ve bunlardan çevirisi çizilenler. */
        var boxes: List<TextBox> = emptyList()
        var drawn: List<TextBox> = emptyList()
        var seen = since
        /** Son okumada yazı yerindeydi. */
        var reading = true
    }

    /**
     * Bir kendi alanın o an bıraktığı yazı: çevirisi çizilen ve çizilmesi beklenen bloklar. [key] değişince alan baştan okunur.
     */
    data class Taken(val drawn: List<TextBox>, val waiting: List<TextBox>, val key: String) {
        val isEmpty get() = key.isEmpty()
        val boxes get() = drawn + waiting
    }

    private val claims = sortedMapOf<String, Claim>()
    private val yielding = HashMap<String, String>()
    private var restUntil: Long? = null

    /** Böyle bir yazı var mı. */
    val any: Boolean @Synchronized get() = claims.isNotEmpty()

    /** [id] otomatik alanının böyle bir yazısı var. */
    @Synchronized
    fun holds(id: String): Boolean = id in claims

    /** [id] otomatik alanı okundu: kenarı aşan yazısının çizilecek blokları; boşsa böyle yazı yok. */
    @Synchronized
    fun read(id: String, boxes: List<TextBox>, now: Long) {
        if (boxes.isEmpty()) {
            claims[id]?.reading = false
            return
        }
        val claim = claims.getOrPut(id) { Claim(now) }
        val drawn = claim.drawn
        claim.drawn = boxes.filter { OwnAreas.covers(drawn, it) }
        claim.boxes = boxes
        claim.reading = true
        claim.seen = now
    }

    /** [id] otomatik alanı bu turda önerildi; [rendered]: çizili bloklarının yeri. */
    @Synchronized
    fun offered(id: String, rendered: List<TextBox>, now: Long) {
        val claim = claims[id] ?: return
        if (claim.reading) claim.seen = now
        val drawn = claim.drawn
        claim.drawn = claim.boxes.filter { OwnAreas.covers(drawn, it) || OwnAreas.covers(rendered, it) }
    }

    /** Otomatik alanın yazısı reddedildi (kapalı tür, gürültü): kendi alan hemen yeniden okur. */
    @Synchronized
    fun reject(id: String, now: Long) {
        if (claims.remove(id) != null) restUntil = now + REST_MS
    }

    @Synchronized
    fun expire(now: Long) {
        for ((id, claim) in claims.entries.map { it.key to it.value }) {
            if (now >= claim.seen && now - claim.seen <= HOLD_MS) continue
            if (claim.drawn.isEmpty()) restUntil = now + REST_MS
            claims.remove(id)
        }
    }

    /** Bu alanın şu an bıraktığı yazı. */
    @Synchronized
    fun taken(region: CropRegion, now: Long): Taken {
        fun here(box: TextBox) = box.left < region.right && box.right > region.left && box.top < region.bottom && box.bottom > region.top
        val drawn = mutableListOf<TextBox>()
        val waiting = mutableListOf<TextBox>()
        val key = mutableListOf<String>()
        for ((id, claim) in claims) {
            val shown = claim.drawn.filter(::here)
            val waits = now - claim.since <= WAIT_MS && now >= (restUntil ?: now)
            val awaited = if (waits) claim.boxes.filter { here(it) && !OwnAreas.covers(claim.drawn, it) } else emptyList()
            if (shown.isEmpty() && awaited.isEmpty()) continue
            drawn.addAll(shown)
            waiting.addAll(awaited)
            key.add(if (awaited.isEmpty()) id else "$id?")
        }
        return Taken(drawn, waiting, key.joinToString(" "))
    }

    /** [id] kendi alanının bıraktığı yazılar: değiştiyse önceki anahtar (yoksa boş), değişmediyse null. */
    @Synchronized
    fun switch(id: String, key: String): String? {
        val before = yielding[id] ?: ""
        if (before == key) return null
        if (key.isEmpty()) yielding.remove(id) else yielding[id] = key
        return before
    }

    /** Artık okunmayan kendi alanlar unutulur. */
    @Synchronized
    fun keep(ids: Set<String>) {
        yielding.keys.retainAll(ids)
    }

    /** Okunan yazılar unutulur (telefon açıldı); kendi alanlar sonraki turda yeniden okunur. */
    @Synchronized
    fun clear() = claims.clear()

    @Synchronized
    fun reset() {
        claims.clear()
        yielding.clear()
        restUntil = null
    }

    companion object {
        const val WAIT_MS = 2_000L
        const val HOLD_MS = 1_000L
        /** Reddedilen ya da hiç çizilmeyen yazıdan sonra bu kadar süre kendi alan beklemez (tekrarlanan ret okumayı durdurmasın). */
        const val REST_MS = 5_000L
    }
}
