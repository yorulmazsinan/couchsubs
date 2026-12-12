// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

/**
 * Telefon uygulamasının bellek koruması (iPhone 1.0.14, #1488, #1490, #1492, #1494: GTA 6 telefon çevirisi açıkken bellek
 * birkaç dakikada sistemin sınırına çıkıyor, uygulama kapanıyordu). Bellek uyarısı gelince (onTrimMemory) ya da bellek
 * sınırın [SHARE] payını geçince: önbellekler boşaltılır, telefon araması birkaç saniye seyrekleşir, kare işleme kısalır
 * (her [FRAME_STRIDE]. kare işlenir). Çeviri kesilmez. iPhone `MemoryGuard.swift` ile aynı kural ve aynı metin.
 */
class MemoryGuard {
    companion object {
        /** Sınırın bu payı geçilince koruma devreye girer (sınır: ayak izi + sistemin daha verebileceği bellek). */
        const val SHARE = 0.6
        const val SPARSE_MS = 5_000L
        const val PHONE_SLOWDOWN = 3
        const val FRAME_STRIDE = 2
        const val CHECK_MS = 1_000L
        const val FLUSH_MS = 10_000L

        /** Ayak izi sınırın [SHARE] payını geçti mi; `availableMb` null (sınır bilinmiyor) ise hayır. */
        fun overLimit(footprintMb: Long, availableMb: Long?): Boolean {
            if (availableMb == null || footprintMb <= 0 || availableMb < 0) return false
            return footprintMb.toDouble() >= SHARE * (footprintMb + availableMb).toDouble()
        }

        /**
         * Bellek sınırın bu payını geçince okuma hattı yeniden kurulur (CS-ESXRNP, CS-U6WG2E: iPhone'da bellek 1,5-2 saatte
         * ~1,7 GB'ı geçip uygulama kapanıyordu, önbellek boşaltma düşürmüyordu). iPhone `MemoryGuard.rebuildShare` ile aynı.
         */
        const val REBUILD_SHARE = 0.8
        /** İki yeniden kurma arasında en az bu kadar geçer. */
        const val REBUILD_MS = 600_000L
        /** Yeniden kurmadan bu kadar sonra bellek yeniden ölçülür ("sonra" değeri). */
        const val REBUILD_SETTLE_MS = 5_000L

        /** Ayak izi sınırın [REBUILD_SHARE] payını geçti mi (okuma hattı yeniden kurulur). */
        fun overRebuildLimit(footprintMb: Long, availableMb: Long?): Boolean {
            if (availableMb == null || footprintMb <= 0 || availableMb < 0) return false
            return footprintMb.toDouble() >= REBUILD_SHARE * (footprintMb + availableMb).toDouble()
        }

        /** "bellek koruması: hat yeniden kuruldu (önce 1720 MB, sonra 1690 MB)" (iPhone ile aynı metin). */
        fun rebuildLine(beforeMb: Long, afterMb: Long): String =
            "bellek koruması: hat yeniden kuruldu (önce $beforeMb MB, sonra $afterMb MB)"

        /** "bellek koruması: 1250 MB, önbellek boşaltıldı" */
        fun line(memoryMb: Long): String = "bellek koruması: $memoryMb MB, önbellek boşaltıldı"
    }

    /** Kare sonucu: [takes] bu kare işlensin mi; [flush] önbellek boşaltılmalıysa ölçülen bellek (MB). */
    data class Frame(val takes: Boolean, val flush: Long?)

    /** Okuma hattının yeniden kurulması: şimdi kurulmalı ([Now]) ya da kurulduktan sonraki ölçüm ([Settled]). */
    sealed class Rebuild {
        data class Now(val beforeMb: Long) : Rebuild()
        data class Settled(val beforeMb: Long, val afterMb: Long) : Rebuild()
    }

    private var rebuildCheckedAt: Long? = null
    private var rebuiltAt: Long? = null
    private var rebuiltFrom: Long? = null

    private var sparseUntil: Long? = null
    private var checkedAt: Long? = null
    private var flushedAt: Long? = null
    private var frames = 0

    @Synchronized fun sparse(now: Long): Boolean {
        val until = sparseUntil ?: return false
        return now < until && until - now <= SPARSE_MS
    }

    /** Telefon aramasının aralık katsayısı (1 olağan). */
    @Synchronized fun phoneFactor(now: Long): Int = if (sparse(now)) PHONE_SLOWDOWN else 1

    /** Sistem bellek uyarısı gönderdi: seyrekleşir. Önbellek boşaltılmalıysa true (en çok [FLUSH_MS]'de bir). */
    @Synchronized fun warned(now: Long): Boolean {
        sparseUntil = now + SPARSE_MS
        return takeFlush(now)
    }

    /** Kare geldi: [CHECK_MS]'de bir bellek ölçülür ([measure]: ayak izi ve sistemin verebileceği, MB). */
    @Synchronized fun frame(now: Long, measure: () -> Pair<Long, Long?>): Frame {
        var flush: Long? = null
        val checked = checkedAt
        if (checked == null || now < checked || now - checked >= CHECK_MS) {
            checkedAt = now
            val (footprint, available) = measure()
            if (overLimit(footprint, available)) {
                sparseUntil = now + SPARSE_MS
                if (takeFlush(now)) flush = footprint
            }
        }
        if (!sparse(now)) {
            frames = 0
            return Frame(true, flush)
        }
        frames++
        return Frame(frames % FRAME_STRIDE == 1 || FRAME_STRIDE <= 1, flush)
    }

    /**
     * Kare geldi: [CHECK_MS]'de bir bakılır. Bellek [REBUILD_SHARE]'i geçtiyse (en çok [REBUILD_MS]'de bir) [Rebuild.Now]:
     * okuma hattı (okuyucular, ek alan ve ekran yazısı hafızaları) yeniden kurulmalı; [REBUILD_SETTLE_MS] sonra
     * [Rebuild.Settled] ile önce/sonra. iPhone `MemoryGuard.rebuild` ile aynı.
     */
    @Synchronized fun rebuild(now: Long, measure: () -> Pair<Long, Long?>): Rebuild? {
        val checked = rebuildCheckedAt
        if (checked != null && now >= checked && now - checked < CHECK_MS) return null
        rebuildCheckedAt = now
        val from = rebuiltFrom
        val at = rebuiltAt
        if (from != null && at != null) {
            if (now >= at && now - at < REBUILD_SETTLE_MS) return null
            rebuiltFrom = null
            return Rebuild.Settled(from, measure().first)
        }
        if (at != null && now >= at && now - at < REBUILD_MS) return null
        val (footprint, available) = measure()
        if (!overRebuildLimit(footprint, available)) return null
        rebuiltAt = now
        rebuiltFrom = footprint
        return Rebuild.Now(footprint)
    }

    private fun takeFlush(now: Long): Boolean {
        val at = flushedAt
        if (at != null && now >= at && now - at < FLUSH_MS) return false
        flushedAt = now
        return true
    }

    @Synchronized fun reset() {
        sparseUntil = null
        checkedAt = null
        flushedAt = null
        frames = 0
        rebuildCheckedAt = null
        rebuiltAt = null
        rebuiltFrom = null
    }
}
