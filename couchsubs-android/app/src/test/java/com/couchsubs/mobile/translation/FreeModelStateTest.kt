// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.translation

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** Ücretsiz model gerekip inmemişse "İndir" kartı çıkar ve model inene dek kalır (GitHub #1977). Swift: FallbackDownloadTests. */
class FreeModelStateTest {
    /** Çevrimiçi motor çeviriyorsa inmeyen yedek model söylenmez. */
    @Test fun unusedFallbackIsNotAskedFor() {
        val failed = FreeModelState().started().finished(ModelDownloadProblem.NETWORK, required = false)
        assertFalse(failed.needed)
        assertFalse(FreeModelState().started().finished(null, required = false).needed)
    }

    /** Yedek gerekip model yoksa uyarı model inene dek durur; nedeni kaybolmaz, yeniden indirirken de görünür kalır. */
    @Test fun neededFallbackStaysUntilItIsDownloaded() {
        val failed = FreeModelState().started().finished(ModelDownloadProblem.STORAGE, required = false).lineFailed()
        assertTrue(failed.needed)
        assertEquals(ModelDownloadProblem.STORAGE, failed.problem)
        assertEquals(failed, failed.lineFailed())

        val again = failed.started()
        assertTrue(again.needed)
        assertTrue(again.downloading)
        assertNull(again.problem)
        assertTrue(again.finished(ModelDownloadProblem.NETWORK, required = false).needed)
        assertEquals(FreeModelState(), again.finished(null, required = false))
    }

    /** Uygulama yeniden açılınca (yalnız "gerekti" saklanır) model inene dek kart durur. */
    @Test fun neededSurvivesARestart() {
        val reopened = FreeModelState(needed = true)
        assertTrue(reopened.lineFailed().needed)
        assertEquals(FreeModelState(), reopened.started().finished(null, required = false))
    }

    /** İlk indirme sürerken yedeğe düşen satır: kart "İndiriliyor…" ile çıkar, inince kalkar. */
    @Test fun lineDuringTheFirstDownloadShowsTheProgress() {
        val state = FreeModelState().started().lineFailed()
        assertTrue(state.needed)
        assertTrue(state.downloading)
        assertFalse(state.finished(null, required = false).needed)
    }

    /** Model hazırken olan hata (ör. ML Kit zaman aşımı) indirme sorunu sayılmaz. */
    @Test fun failureWithAReadyModelIsNotADownload() {
        assertFalse(FreeModelState().started().finished(null, required = true).lineFailed().needed)
    }

    /** Çeviri indirme sürerken durdurulunca hata yazılmaz; yedek gerekmişse kart yine "İndir" ile durur. */
    @Test fun stoppingDuringTheDownloadIsNotAProblem() {
        assertEquals(FreeModelState(), FreeModelState().started().cancelled())
        assertEquals(FreeModelState(needed = true), FreeModelState().started().lineFailed().cancelled())
    }

    /** Ücretsiz çeviri seçiliyse inmeyen model ilk satır beklenmeden söylenir. */
    @Test fun freeEngineNeedsTheModelAtOnce() {
        assertTrue(FreeModelState().started().finished(ModelDownloadProblem.TIMEOUT, required = true).needed)
    }
}
