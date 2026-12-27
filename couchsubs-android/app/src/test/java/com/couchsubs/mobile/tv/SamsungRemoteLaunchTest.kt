// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.tv

import android.app.Application
import androidx.test.core.app.ApplicationProvider
import com.couchsubs.mobile.settings.AppSettings
import com.couchsubs.mobile.tv.samsung.SdbOpen
import com.couchsubs.mobile.ui.screenshots.FakeAndroidKeyStore
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/**
 * #1862: Samsung'da açma denemesinin akışı. TV adresi bu bilgisayarın kendisi (127.0.0.1, 8002'de dinleyen yok): 8002'ye
 * gidilip gidilmediği tvinstall.log satırlarından görülür.
 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = Application::class)
class SamsungRemoteLaunchTest {
    private val host = "127.0.0.1"
    private lateinit var settings: AppSettings
    private val lines = mutableListOf<String>()
    private val results = mutableListOf<TvOpenProblem?>()
    private val sdbOpens = mutableListOf<Boolean>()

    @Before
    fun setUp() {
        FakeAndroidKeyStore.install()
        settings = AppSettings(ApplicationProvider.getApplicationContext())
        settings.installedTv = InstalledTv(TvBrand.SAMSUNG, host)
        settings.samsungSdbHost = null
        TvSessionLauncher.samsungAppConnected(host)
    }

    private fun launch(ask: SamsungOpenAsk, sdb: SdbOpen, connected: () -> Boolean = { false }, relocate: () -> Boolean = { false }) {
        lines.clear()
        TvSessionLauncher.launch(settings, 8787, "anahtar", connected = connected, onOpenResult = { results += it },
            openWithSdb = { restart -> sdbOpens += restart; sdb }, installLog = { lines += it }, relocate = relocate, ask = ask, active = { true })
    }

    private fun background() = SamsungOpenAsk().apply { connected() }

    /** Uygulama bağlı: sdb de 8002 de açılmaz. */
    @Test fun connectedAppIsNotTouched() {
        launch(SamsungOpenAsk(), SdbOpen.UNREACHABLE, connected = { true })
        assertEquals(emptyList<Boolean>(), sdbOpens)
        assertEquals(emptyList<String>(), lines)
        assertEquals(listOf<TvOpenProblem?>(null), results)
    }

    /** sdb denenirken uygulama kendisi bağlandı: 8002 açılmaz. */
    @Test fun appThatConnectsDuringTheAttemptIsNotTouched() {
        var checks = 0
        launch(SamsungOpenAsk(), SdbOpen.UNREACHABLE, connected = { checks++ > 0 })
        assertEquals(listOf(SamsungRemoteRule.connectedLine(host)), lines)
        assertEquals(listOf<TvOpenProblem?>(null), results)
    }

    /** sdb ile açılan TV'de kısa kesinti: arka plan iki deneme bekler, sonra 8002. Çeviri başlangıcı beklemez. */
    @Test fun backgroundWaitsForSdbOnATvThatOpensWithIt() {
        launch(SamsungOpenAsk(), SdbOpen.LAUNCHED)
        assertEquals(host, settings.samsungSdbHost)
        results.clear()

        val ask = background()
        launch(ask, SdbOpen.UNREACHABLE)
        assertEquals(listOf(SamsungRemoteRule.waitLine(host)), lines)
        assertEquals(listOf<TvOpenProblem?>(TvOpenProblem.UNREACHABLE), results)
        launch(ask, SdbOpen.UNREACHABLE)
        assertEquals(emptyList<String>(), lines)   // aynı satır yinelenmez
        assertEquals(2, ask.waits)
        launch(ask, SdbOpen.UNREACHABLE)
        assertEquals(SamsungRemoteRule.remoteLine(host, SdbOpen.UNREACHABLE, false), lines.first())

        TvSessionLauncher.samsungAppConnected(host)
        launch(SamsungOpenAsk(), SdbOpen.UNREACHABLE)
        assertEquals(SamsungRemoteRule.remoteLine(host, SdbOpen.UNREACHABLE, false), lines.first())
        assertEquals(SamsungRemoteRule.noConnectionLine(host), lines.last())
        // 8002'ye de ulaşılamadı: TV ağda değildi, sdb bilgisi kalır.
        assertEquals(host, settings.samsungSdbHost)
    }

    /** sdb'nin hiç çalışmadığı TV'de (ve TV sdb'de yanıt verip açmadıysa) arka plan 8002'yi eskisi gibi kullanır. */
    @Test fun backgroundUsesRemoteWhenSdbNeverWorkedOrAnswered() {
        launch(background(), SdbOpen.UNREACHABLE)
        assertEquals(SamsungRemoteRule.remoteLine(host, SdbOpen.UNREACHABLE, false), lines.first())
        settings.samsungSdbHost = host
        launch(background(), SdbOpen.FAILED)
        assertEquals(SamsungRemoteRule.remoteLine(host, SdbOpen.FAILED, false), lines.first())
    }

    /** TV yeni adresteyse beklemeden önce orada denenir (Samsung 55QN70F, #1540). */
    @Test fun movedTvIsStillFoundBeforeWaiting() {
        settings.samsungSdbHost = host
        var relocations = 0
        launch(background(), SdbOpen.UNREACHABLE, relocate = { relocations++; true })
        assertEquals(1, relocations)
        assertEquals(listOf(false, false), sdbOpens)
        assertTrue(lines.toString(), lines.first().contains("yeni adreste"))
        assertEquals(SamsungRemoteRule.waitLine(host), lines.last())
    }

    /** Günlük satırlarında jeton yazmaz, yalnız saklı izin olduğu söylenir. */
    @Test fun storedPermissionIsSaidButNeverWritten() {
        settings.secrets.put("tv.control.SAMSUNG.$host", "gizli-jeton")
        launch(SamsungOpenAsk(), SdbOpen.UNREACHABLE)
        assertEquals(SamsungRemoteRule.remoteLine(host, SdbOpen.UNREACHABLE, true), lines.first())
        assertNull(lines.firstOrNull { it.contains("gizli-jeton") })
        settings.secrets.put("tv.control.SAMSUNG.$host", null)
    }
}
