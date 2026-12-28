// SPDX-License-Identifier: AGPL-3.0-only

package com.couchsubs.mobile.core

/**
 * GTA 6 haritası ekranda mı: haritanın yazısını (tuş çubuğu, [UiCommands.isMapScreen]) okuyan alanlar (CS-37EEVX, CS-M56QGJ,
 * Windows beta.135). Yanında liste paneli olmayan haritayı dedektör bulamıyor; harita yalnız okunan yazıdan anlaşılıyordu ve
 * son okumadan 3 sn sonra kapanmış sayılıyordu. Değişmeyen alan yeniden okunmadığı için harita açıkken durum 5,5 sn'de bir
 * gidip geliyordu.
 *
 * Artık yazıyı okuyan alan ekranda durdukça harita sürer (her tur sonunda [settle]). Alan başka yazı ya da boş okununca harita
 * aynı turda kapanır: altyazı bekletilmez. Alan okunmadan kalktıysa (görev kartı açılınca dedektör alanları yeniden kuruyor)
 * yazıyı başka alanın okuması bir tur beklenir. Alan yalnız başka alana yol verdiyse ([release]) son okumadan sonra [HOLD_MS]
 * beklenir. Mac/iPhone (MapWatch.swift) ve Windows (MapWatch.cs) aynı; ortak deneme dosyası Fixtures/map-watch.json.
 * Kilitsizdir; [RegionWatcher] kendi kilidi altında kullanır.
 */
class MapWatch {
    private val read = HashSet<String>()
    private var seenAt: Long? = null
    private var lost = false
    /** Yazıyı okuyan son alan okunmadan kalktı; bir sonraki tura dek beklenir. */
    private var missing = false

    /** Son okuması haritanın yazısı olan alanlar. */
    val areas: Set<String> get() = read

    /** Haritanın yazısı okundu. true: ilk alan (harita yeni açıldı). */
    fun read(area: String?, now: Long): Boolean {
        seenAt = now
        lost = false
        missing = false
        if (area == null) return false
        val first = read.isEmpty()
        return read.add(area) && first
    }

    /** Alanın yazısı artık haritanın yazısı değil (başka yazı, boş okuma). */
    fun lose(area: String) {
        if (read.remove(area) && read.isEmpty()) lost = true
    }

    /** Alan okunmuyor çünkü yazıyı başka alan okuyor; haritanın kapandığını göstermez. */
    fun release(area: String) {
        read.remove(area)
    }

    /** Tur başı: [ids] bu turda okunan, [offered] önerilen (yol verenler dahil) alanlar. */
    fun keep(ids: Set<String>, offered: Set<String>) {
        if (missing) {
            missing = false
            lost = true
        }
        for (id in read.filter { it !in ids }) {
            read.remove(id)
            if (id !in offered && read.isEmpty()) missing = true
        }
    }

    /** Tur sonu. true: harita ekranda; false: bu turda kapandı; null: henüz belli değil. */
    fun settle(now: Long): Boolean? {
        if (read.isNotEmpty()) {
            seenAt = now
            lost = false
            missing = false
            return true
        }
        if (!lost) return null
        lost = false
        seenAt = null
        return false
    }

    fun shown(now: Long): Boolean = seenAt?.let { now - it <= HOLD_MS } ?: false

    fun clear() {
        read.clear()
        seenAt = null
        lost = false
        missing = false
    }

    companion object {
        /** Yazıyı okuyan alan yol verdiyse ya da tur dönmüyorsa harita son okumadan sonra bu kadar süre açık sayılır (ms). */
        const val HOLD_MS = 3000L

        /** Harita kapandı (günlük). */
        const val CLOSED_LINE = "harita kapandı: tuş çubuğu artık okunmuyor"
    }
}
