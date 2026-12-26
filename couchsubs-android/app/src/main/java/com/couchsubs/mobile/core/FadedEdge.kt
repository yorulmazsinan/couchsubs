// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import kotlin.math.abs

/**
 * Kaydırılan okuma panelinin üst ya da alt kenarında solan satır (#1385, GTA 6 kitabının "SHOW TEXT" paneli): panel yazıyı
 * kenarda saydamlaştırıp kesiyor, satırın yalnız alt ya da üst yarısı görünüyor. Yazı tanıma onu bozuk okuyor ("arter all.",
 * "cha"), okunan parça tek başına çevrilip panelin kenarına çiziliyordu. Satır kaydırılıp bütünüyle görününce okunur.
 *
 * Soluk satır: sol kenarları hizalı en az [COLUMN] uzun satırın hepsinin üstünde ya da altında, onların sütununda ve komşusuna
 * yakın (kendi sol kenarına bakılmaz: soluk satırın başı okunmayabiliyor); harflerinin kontrastı o satırlarınkinin en çok
 * [FAINT] katı ve kenardan içeri doğru artıyor (kenardaki üçte biri en çok [RAMP] katı). Paragrafın altındaki düz gri not
 * (kontrastı her yerinde aynı) kalır. Mac/iPhone (FadedEdge.swift) ve Windows (FadedEdge.cs) aynı.
 */
internal object FadedEdge {
    const val COLUMN = 3
    const val LONG_WORDS = 5
    const val LEFT = 0.5
    /** Soluk satır ile komşusu arasında en çok bu kadar satır boyu (paragraf arası boş satır dahil). */
    const val GAP = 3.5
    const val FAINT = 0.6
    const val RAMP = 0.75
    const val SAMPLES_X = 160
    const val SAMPLES_Y = 9

    /**
     * Soluk satırların sıraları. [aspect]: alanın en/boy oranı; [contrast]: alana oranlı kutunun [SAMPLES_Y] yatay diliminde
     * harflerin zeminden en büyük farkı (yalnız aday satır varsa sorulur).
     */
    fun lines(lines: List<TextLine>, aspect: Double, contrast: (TextBox) -> List<Int>): Set<Int> {
        val column = longColumn(lines, aspect) ?: return emptySet()
        val first = column.first()
        val last = column.last()
        val height = column.map { it.bottom - it.top }.sorted()[column.size / 2]
        val right = column.maxOf { it.right }
        val result = mutableSetOf<Int>()
        for ((i, line) in lines.withIndex()) {
            val box = line.box ?: continue
            if ((first.left - box.left) * aspect > LEFT * height || box.left >= right) continue
            val above = box.bottom <= first.top + 0.25 * height && first.top - box.bottom <= GAP * height
            val below = box.top >= last.bottom - 0.25 * height && box.top - last.bottom <= GAP * height
            if (!above && !below) continue
            val own = contrast(box)
            val near = (if (above) column.take(COLUMN) else column.takeLast(COLUMN)).map { contrast(it).maxOrNull() ?: 0 }.sorted()
            val edge = (if (above) own.take(SAMPLES_Y / 3) else own.takeLast(SAMPLES_Y / 3)).maxOrNull() ?: 0
            val peak = own.maxOrNull() ?: 0
            if (peak <= FAINT * near[near.size / 2] && edge <= RAMP * peak) result += i
        }
        return result
    }

    /** Uzun satırların en kalabalık hizalı sütunu, yukarıdan aşağı; [COLUMN] satırdan azsa null. */
    fun longColumn(lines: List<TextLine>, aspect: Double): List<TextBox>? {
        val boxes = lines.filter { line -> line.text.split(' ').count { it.isNotEmpty() } >= LONG_WORDS }.mapNotNull { it.box }
        val best = boxes.map { box -> boxes.filter { abs(it.left - box.left) * aspect <= LEFT * (box.bottom - box.top) } }.maxByOrNull { it.size }
        return best?.takeIf { it.size >= COLUMN }?.sortedBy { it.top }
    }

    /**
     * Kutunun dilimlerindeki kontrast ([luma]: görüntünün parlaklığı): dilimin en parlak noktası ile kutunun ortancası (zemin)
     * arasındaki fark.
     */
    fun rows(box: TextBox, width: Int, height: Int, luma: (Int, Int) -> Int): List<Int> {
        if (width <= 0 || height <= 0 || box.right <= box.left || box.bottom <= box.top) return emptyList()
        val all = IntArray(SAMPLES_X * SAMPLES_Y)
        val peaks = IntArray(SAMPLES_Y)
        for (r in 0 until SAMPLES_Y) {
            val y = ((box.top + (r + 0.5) * (box.bottom - box.top) / SAMPLES_Y) * height).toInt().coerceIn(0, height - 1)
            for (c in 0 until SAMPLES_X) {
                val x = ((box.left + (c + 0.5) * (box.right - box.left) / SAMPLES_X) * width).toInt().coerceIn(0, width - 1)
                val value = luma(x, y)
                peaks[r] = maxOf(peaks[r], value)
                all[r * SAMPLES_X + c] = value
            }
        }
        all.sort()
        return peaks.map { maxOf(0, it - all[all.size / 2]) }
    }

    /** Okunan alanın görüntüsünden (kutular ona oranla). Oranlara bakıldığı için sınırlı aralıktaki parlaklık açılmaz. */
    fun sampler(frame: GrayFrame): (TextBox) -> List<Int> = { box ->
        if (frame.isValid) rows(box, frame.width, frame.height) { x, y -> frame.at(x, y) } else emptyList()
    }
}
