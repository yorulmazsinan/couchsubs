// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.tv

import com.couchsubs.mobile.tv.samsung.SdbOpen
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * sdb açamayınca 8002 uzaktan kumanda bağlantısına geçilsin mi (#1862). Ortak deneme dosyası
 * fixtures/samsung-remote-rule.json (core/Tests/CouchSubsCoreTests/Fixtures kopyası; Mac/iPhone ve Windows
 * `SamsungRemoteRuleTests` aynı dosyayı okur).
 */
class SamsungRemoteRuleTest {
    private fun items(name: String): List<JSONObject> {
        val stream = javaClass.classLoader!!.getResourceAsStream("fixtures/samsung-remote-rule.json")!!
        val array = JSONObject(stream.bufferedReader(Charsets.UTF_8).readText()).getJSONArray(name)
        assertTrue(name, array.length() > 5)
        return (0 until array.length()).map { array.getJSONObject(it) }
    }

    private fun sdb(name: String) = SdbOpen.valueOf(name.uppercase(java.util.Locale.ROOT))

    @Test fun steps() {
        for (item in items("steps")) {
            assertEquals(item.getString("name"), SamsungRemoteStep.valueOf(item.getString("step").uppercase(java.util.Locale.ROOT)),
                SamsungRemoteRule.step(item.getBoolean("connected"), item.getBoolean("asked"), sdb(item.getString("sdb")),
                    item.getBoolean("sdbKnown"), item.optInt("waits", 0)))
        }
    }

    @Test fun asks() {
        for (item in items("asks")) {
            val ask = SamsungOpenAsk()
            val events = item.getJSONArray("events")
            for (i in 0 until events.length()) when (val event = events.getString(i)) {
                "connected" -> ask.connected()
                "request" -> ask.request()
                "waited" -> ask.waited()
                else -> throw AssertionError(event)
            }
            assertEquals(item.getString("name"), item.getBoolean("asked"), ask.asked)
            assertEquals(item.getString("name"), item.getInt("waits"), ask.waits)
        }
    }

    @Test fun lines() {
        for (item in items("lines")) {
            val host = item.getString("host")
            val line = when (val kind = item.getString("kind")) {
                "remote" -> SamsungRemoteRule.remoteLine(host, sdb(item.getString("sdb")), item.getBoolean("permission"))
                "wait" -> SamsungRemoteRule.waitLine(host)
                "connected" -> SamsungRemoteRule.connectedLine(host)
                "notSent" -> SamsungRemoteRule.notSentLine(host)
                "sent" -> SamsungRemoteRule.sentLine(host)
                "noConnection" -> SamsungRemoteRule.noConnectionLine(host)
                else -> throw AssertionError(kind)
            }
            assertEquals(item.getString("text"), line)
        }
    }

    /** Bekçi: uygulama bir kez bağlandıktan sonraki denemeler kullanıcının isteği değildir; "Otomatik açmayı dene" isteğidir. */
    @Test fun keeperAsksOnlyUntilTheAppConnects() {
        fun asks(connected: (Long) -> Boolean, retryAt: Long? = null, byUser: Boolean = true): List<Pair<Long, Boolean>> {
            var time = 0L
            var pending = retryAt
            var retried = false
            val ask = SamsungOpenAsk()
            val opens = mutableListOf<Pair<Long, Boolean>>()
            TvSessionLauncher.keepSamsungOpen(InstalledTv(TvBrand.SAMSUNG, "192.168.1.50"), connected = { connected(time) },
                active = { time < 180_000 }, now = { time }, ask = ask,
                retryAsked = { (retried && byUser).also { retried = false } },
                sleep = {
                    time += it
                    if (pending != null && time >= pending!!) { pending = null; retried = true; true } else false
                }) { opens += time to ask.asked }
            return opens
        }
        // Hiç bağlanmadı: çeviri başlangıcındaki istek sürer.
        assertEquals(listOf(30_000L to true, 90_000L to true), asks({ false }))
        // Bağlandı, sonra koptu: arka plan denemesi.
        assertEquals(listOf(60_000L to false, 120_000L to false), asks({ it < 60_000 }))
        // Kullanıcı istedi.
        assertEquals(listOf(60_000L to false, 75_000L to true, 105_000L to true, 165_000L to true), asks({ it < 60_000 }, retryAt = 75_000))
        // TV alındı göndermeyi bıraktı: hizmet kendisi yeniler, istek sayılmaz.
        assertEquals(listOf(60_000L to false, 75_000L to false, 105_000L to false, 165_000L to false),
            asks({ it < 60_000 }, retryAt = 75_000, byUser = false))
    }

    @Test fun retryRemembersWhoAsked() {
        TvOpenRetry.clear()
        TvOpenRetry.request(byUser = false)
        assertTrue(TvOpenRetry.take())
        assertEquals(false, TvOpenRetry.takeAsked())
        TvOpenRetry.request()
        TvOpenRetry.request(byUser = false)
        assertEquals(true, TvOpenRetry.takeAsked())
        assertEquals(false, TvOpenRetry.takeAsked())
        TvOpenRetry.request()
        TvOpenRetry.clear()
        assertEquals(false, TvOpenRetry.take())
        assertEquals(false, TvOpenRetry.takeAsked())
    }

    /** Yinelenen satır TV uygulaması yeniden bağlanana kadar bir kez yazılır. */
    @Test fun sameLineIsWrittenOnceUntilTheAppConnects() {
        val host = "192.168.1.91"
        TvSessionLauncher.samsungAppConnected(host)
        val log = mutableListOf<String>()
        val install = mutableListOf<String>()
        repeat(3) { TvSessionLauncher.samsungNote(SamsungRemoteRule.waitLine(host), { log += it }, { install += it }) }
        assertEquals(1, log.size)
        assertEquals(log, install)
        TvSessionLauncher.samsungAppConnected(host)
        TvSessionLauncher.samsungNote(SamsungRemoteRule.waitLine(host), { log += it }, { install += it })
        assertEquals(2, install.size)
    }
}
