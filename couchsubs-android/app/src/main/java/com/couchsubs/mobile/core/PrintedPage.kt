// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

/**
 * Oyuncunun elinde ya da masada duran basılı sayfa (kitap, dergi, mektup). #1385 (Xbox, GTA 6 "PASSION B.C." kitabı): kitap
 * açılınca iki sayfası görünür (loş ışık, hafif eğik, koyu yazı); "SHOW TEXT" aynı metni yanda düz bir okuma panelinde açar.
 * Sayfanın yazısı otomatik ekran yazısına, hazır alanlara ve altyazı hattına giriyor, aynı metin panelden ve sayfadan iki
 * kez, sayfadan yarım yarım çevrilip üst üste çiziliyordu; ekran da menü sayılıp ("kâğıt kartı") kitap kapanana dek menü
 * kalıyor, altyazı bekletiliyordu.
 *
 * Sayfa çevrilmez: yazısı eğik ve perspektiflidir, her okumada başka bölünür; oyun okunacak metni zaten düz panelde verir.
 * Sayfa bulunur ([tiles], [ScreenTextDetector] her örnekte), okunan satırlardan sayfanın üstünde duran koyu yazılılar atılır
 * ([split]). Panelin ve tuş çubuğunun açık renkli yazısına, sayfanın önündeki beyaz altyazıya dokunulmaz. Kitaba, oyuna ve
 * metne özel bir şey yoktur. Mac/iPhone (PrintedPage.swift) ve Windows (PrintedPage.cs) aynı; ortak deneme dosyası
 * testdata/frames/ocr/printed-page.json.
 */
object PrintedPage {
    /** Altyazı günlüğündeki atılma nedeni. */
    const val REASON = "elde tutulan sayfanın yazısı (kitap, dergi)"
    /** Sayfa en az bu kadar karo (ekranın sekizde biri): okunacak kadar yakın tutulan kâğıt. */
    const val MIN_TILES = 72
    /**
     * Kâğıdın tonunun çeyrekler açıklığı bundan büyükse kâğıt sahnenin ışığındadır. Düz arayüz kartının her yeri aynı
     * tondadır (Lies of P eğitim kartı 1-7; GTA 6 kitabı 13-24).
     */
    const val EVEN_TONE = 12.0
    /** Kitabın iki yaprağı arasında (cilt payı) en çok bu kadar sütun. */
    const val FACING_GAP = 4

    private class Sheet(val tiles: List<Int>) {
        val left = tiles.minOf { it % ScreenTextDetector.COLUMNS }
        val right = tiles.maxOf { it % ScreenTextDetector.COLUMNS }
        val top = tiles.minOf { it / ScreenTextDetector.COLUMNS }
        val bottom = tiles.maxOf { it / ScreenTextDetector.COLUMNS }
        val columns get() = right - left + 1
        val rows get() = bottom - top + 1
    }

    /**
     * Karo ızgarasında ([ScreenTextDetector.COLUMNS] x [ScreenTextDetector.ROWS]) sayfanın karoları. [surface]: düz kâğıt
     * zemin karosu, [text]: koyu yazılı kâğıt karosu, [tone]: kâğıdın karodaki ortalama tonu. Kâğıt karolarının bileşeni
     * ekranın kenarına değmez, en az kâğıt kartı boyunda ve doluluğunda, en az PAPER_CARD_TILES yazılı karosu var ve tonu düz
     * değil. Her satırda bileşenin ilk karosundan sonuncusuna kadarı sayfadır (cilt payı, koyu yazı ve gölge karoları dahil).
     * Gökyüzü, duvar ve harita kenara değer; duvar ilanı küçük, kart düzdür.
     */
    internal fun tiles(surface: BooleanArray, text: BooleanArray, tone: DoubleArray): BooleanArray {
        val columns = ScreenTextDetector.COLUMNS
        val page = BooleanArray(surface.size)
        if (surface.count { it } < MIN_TILES) return page
        val written = ScreenTextDetector.components(surface).map { Sheet(it) }.filter { sheet ->
            sheet.left >= 1 && sheet.top >= 1 && sheet.right <= columns - 2 && sheet.bottom <= ScreenTextDetector.ROWS - 2 &&
                sheet.tiles.count { text[it] } >= ScreenTextDetector.PAPER_CARD_TILES
        }
        val sheets = written.filter { sheet ->
            val tones = sheet.tiles.map { tone[it] }.sorted()
            sheet.columns >= ScreenTextDetector.PAPER_CARD_COLUMNS && sheet.rows >= ScreenTextDetector.PAPER_CARD_ROWS &&
                sheet.tiles.size >= MIN_TILES && sheet.tiles.size >= ScreenTextDetector.PAPER_CARD_FILL * sheet.columns * sheet.rows &&
                tones[tones.size * 3 / 4] - tones[tones.size / 4] > EVEN_TONE
        }
        // Karşı yaprak: gölgede kalan sayfa küçük ya da parçalı bulunur; bulunan sayfanın hemen yanındaysa o da sayfadır.
        for (part in written) {
            if (sheets.none { part.left <= it.right + FACING_GAP && it.left <= part.right + FACING_GAP && part.top <= it.bottom && it.top <= part.bottom }) continue
            for (row in part.tiles.groupBy { it / columns }.values) for (tile in row.min()..row.max()) page[tile] = true
        }
        return page
    }

    /** Sayfanın yetiştiği karolar (uçlar dahil). */
    internal class Reach(val left: Int, val top: Int, val right: Int, val bottom: Int)

    /**
     * Bulunan sayfanın ([tiles]) yetiştiği yer: yanlara sayfanın eni, yukarı ve aşağı boyunun yarısı kadar geniş. Loş ışıkta
     * karşı yaprağın ve sayfanın gölgedeki ucunun kâğıdı karo ölçüsünde kâğıt sayılmayacak kadar koyudur (kullanıcının koyu
     * akışında kitabın yarısı), ama yazısı yine zemininden koyudur: burada satırın rengine bakılır ([split]).
     */
    internal fun reach(page: BooleanArray): Reach? {
        val columns = ScreenTextDetector.COLUMNS
        val own = page.indices.filter { page[it] }
        if (own.isEmpty()) return null
        val top = own.first() / columns
        val bottom = own.last() / columns
        val left = own.minOf { it % columns }
        val right = own.maxOf { it % columns }
        val width = right - left + 1
        val half = (bottom - top + 1) / 2
        return Reach(maxOf(0, left - width), maxOf(0, top - half), minOf(columns - 1, right + width), minOf(ScreenTextDetector.ROWS - 1, bottom + half))
    }

    /**
     * Okumanın sayfada duran satırları (ikinci). [place]: okunan alanın karedeki yeri, [onPage]: karedeki kutu sayfanın
     * yanında mı ([ScreenTextDetector.onPage]), [ink]: alana oranlı kutunun yazısı koyu mu (true), açık mı (false), belirsiz
     * mi (null; [InkTone.pageSampler]). Koyu satır atılır; atılan satırın hemen üstündeki ya da altındaki belirsiz satır da
     * (perspektifte iyice eğik satırın kutusu komşu satırlara taşar, rengi ölçülemez; [follows]). Açık renkli yazı hep kalır.
     */
    internal fun split(
        reading: Reading, place: TextBox, onPage: (TextBox) -> Boolean, ink: (TextBox) -> Boolean?,
    ): Pair<Reading, List<TextLine>> {
        val on = reading.lines.indices.filter { i -> reading.lines[i].box?.let { onPage(it.placedIn(place)) } ?: false }
        if (on.isEmpty()) return reading to emptyList()
        val inks = on.map { ink(reading.lines[it].box!!) }
        val dropped = on.filterIndexed { n, _ -> inks[n] == true }.toMutableSet()
        if (dropped.isEmpty()) return reading to emptyList()
        val unsure = on.filterIndexed { n, _ -> inks[n] == null }.toMutableList()
        while (true) {
            val next = unsure.firstOrNull { i -> dropped.any { follows(reading.lines[i].box!!, reading.lines[it].box!!) } } ?: break
            dropped += next
            unsure -= next
        }
        return Reading(reading.lines.filterIndexed { i, _ -> i !in dropped }) to dropped.sorted().map { reading.lines[it] }
    }

    /** [box] öteki satırın hemen üstünde ya da altında mı: kısasının en az yarısı kadar yatay örtüşüyor, araları en çok bir satır boyu. */
    private fun follows(box: TextBox, other: TextBox): Boolean {
        val across = minOf(box.right, other.right) - maxOf(box.left, other.left)
        val gap = maxOf(box.top, other.top) - minOf(box.bottom, other.bottom)
        return across >= 0.5 * minOf(box.right - box.left, other.right - other.left) &&
            gap <= minOf(box.bottom - box.top, other.bottom - other.top)
    }
}
