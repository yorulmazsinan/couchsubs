// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.tv

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test

/** Altyazı hedefinde TV seçimi (iPhone TargetScreen ile aynı): seçilen TV çeviride açılacak TV olur. */
class TvChoiceTest {
    private val lg = FoundTv("Salon", "192.168.1.30", TvBrand.LG)
    private val samsung = FoundTv("Yatak odası", "192.168.1.31", TvBrand.SAMSUNG)

    @Test
    fun choosingAnotherTvReplacesTheTarget() {
        val installed = InstalledTv(TvBrand.SAMSUNG, "192.168.1.31", 5555, "0.9.50")
        assertEquals(InstalledTv(TvBrand.LG, "192.168.1.30"), TvChoice.select(installed, lg))
        assertSame(installed, TvChoice.select(installed, samsung))
    }

    @Test
    fun savedTvStaysListedWhenItIsNotSeen() {
        val saved = InstalledTv(TvBrand.LG, "10.0.0.8")
        val list = TvChoice.list(listOf(samsung), saved, "Mutfak")
        assertEquals(listOf(FoundTv("Mutfak", "10.0.0.8", TvBrand.LG), samsung), list)
        assertEquals(listOf(lg), TvChoice.list(listOf(lg), InstalledTv(TvBrand.LG, "192.168.1.30"), "x"))
        assertTrue(TvChoice.isSelected(list[0], saved))
        assertFalse(TvChoice.isSelected(samsung, saved))
    }

    /** "TV'de kurdum, devam" (Play Store) ve elle seçilen Android TV: adres bilinmez (iPhone PairedTVTests ile aynı kural). */
    @Test
    fun androidTvWithoutAddressKeepsSavedAndroidTvAndDropsOtherBrands() {
        val saved = InstalledTv(TvBrand.ANDROID_TV, "192.168.1.40", 5555, "0.9.149")
        assertSame(saved, TvChoice.withoutAddress(saved))
        assertNull(TvChoice.withoutAddress(null))
        assertNull(TvChoice.withoutAddress(InstalledTv(TvBrand.LG, "192.168.1.30")))
        // Adressiz seçim, TV uygulaması eşleşince tamamlanır.
        assertTrue(PairedTv.shouldAdopt("192.168.1.40", TvChoice.withoutAddress(InstalledTv(TvBrand.LG, "192.168.1.30"))))
    }

    @Test
    fun awaitsTvUntilItIsPaired() {
        assertTrue(TvChoice.awaitsTv(null, "Android TV"))
        assertFalse(TvChoice.awaitsTv(null, null))
        assertFalse(TvChoice.awaitsTv(InstalledTv(TvBrand.ANDROID_TV, "192.168.1.40"), "Android TV"))
    }
}
