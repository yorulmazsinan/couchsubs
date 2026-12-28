// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.util.Locale

/**
 * Otomatik ekran yazısı alanlarının yeri günlükte (CS-HHF85X tanısı). Portreli bir görev kartının gövdesi soldan kesik
 * okunmuştu; alanın yeri ve solundaki karoların neden alana girmediği günlükte görünmüyordu. Yalnız metin üretir, okumayı
 * değiştirmez. Mac/iPhone (AutoAreaTrace.swift) ve Windows (AutoAreaTrace.cs) aynı satırları yazar; ortak deneme dosyası
 * auto-area-trace.json.
 */
object AutoAreaTrace {
    /** Önerilen alan: yeri ve hemen solundaki reddedilmiş karolar ([leftRejected]). */
    data class Place(val region: CropRegion, val left: Int = 0)

    /** Satırda en çok bu kadar alanın yeri yazılır. */
    const val MAX_PLACES = 4
    /** Alanın solunda bu kadar sütuna bakılır. */
    const val LEFT_COLUMNS = 3
    /** Reddedilen alanın karosu bu kadar süre içinde değiştiyse okunan kare ekrandakinden eski olabilir. */
    const val CHANGED_MS = 1_000L
    /** [rejectLine] en çok bu kadar ms'de bir yazılır. */
    const val REJECT_INTERVAL_MS = 5_000L

    /** "x 0,53-0,82 y 0,36-0,61". */
    fun at(region: CropRegion): String {
        fun f(value: Double) = String.format(Locale.US, "%.2f", value).replace('.', ',')
        return "x ${f(region.left)}-${f(region.right)} y ${f(region.top)}-${f(region.bottom)}"
    }

    /**
     * Alanın yazısının (alan yazıdan bir karo geniş tutulur) solundaki [LEFT_COLUMNS] sütunda, alanın satırlarında
     * reddedilmiş karo sayısı.
     */
    fun leftRejected(region: CropRegion, isRejected: (column: Int, row: Int) -> Boolean): Int {
        val columns = ScreenTextDetector.COLUMNS.toDouble()
        val text = region.left + 1 / columns
        return (0 until ScreenTextDetector.ROWS).sumOf { row ->
            val y = (row + 0.5) / ScreenTextDetector.ROWS
            if (y <= region.top || y >= region.bottom) 0 else (0 until ScreenTextDetector.COLUMNS).count { column ->
                val x = (column + 0.5) / columns
                x < text && x > text - LEFT_COLUMNS / columns && isRejected(column, row)
            }
        }
    }

    /** Alan sayısı satırının ([AutoAreaLog]) eki: " (x 0,53-0,82 y 0,36-0,61, solda 3 ret; …), reddedilmiş karo 14". */
    fun places(places: List<Place>, rejected: Int): String {
        val list = places.take(MAX_PLACES).map { at(it.region) + (if (it.left > 0) ", solda ${it.left} ret" else "") } +
            (if (places.size > MAX_PLACES) listOf("+${places.size - MAX_PLACES}") else emptyList())
        return (if (list.isEmpty()) "" else " (" + list.joinToString("; ") + ")") + (if (rejected > 0) ", reddedilmiş karo $rejected" else "")
    }

    /** Alanın satırlarının en az yarısı (en az ikisi) sol kenarda kesikse günlük satırı. */
    fun cutLine(region: CropRegion, lines: List<TextLine>): String? {
        val cut = lines.filter { RegionWatcher.cutAtAreaLeftEdge(it, region) }
        if (cut.size < 2 || cut.size * 2 < lines.size) return null
        return "otomatik alan ${at(region)}: sol kenarda kesik satır ${cut.size}/${lines.size} (\"${cut[0].text.take(30)}\")"
    }

    /** Reddedilen alanın karoları az önce değiştiyse günlük satırı. [ages]: her karonun son değişiminden bu yana geçen ms. */
    fun rejectLine(region: CropRegion, ages: List<Long>): String? {
        val changed = ages.filter { it < CHANGED_MS }
        val newest = changed.minOrNull() ?: return null
        return "otomatik alan ${at(region)}: reddedildi, son 1 sn'de değişen karo ${changed.size}/${ages.size} (en yenisi $newest ms önce)"
    }
}
