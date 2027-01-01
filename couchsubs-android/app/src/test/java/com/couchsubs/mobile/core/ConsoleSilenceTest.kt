// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * PS5'in oturum ortasında tamamen susması ve ağa duyuru (#1862). Ortak deneme dosyası fixtures/console-silence.json
 * (core/Tests/CouchSubsCoreTests/Fixtures kopyası; Mac/iPhone ve Windows `ConsoleSilenceTests` aynı dosyayı okur).
 */
class ConsoleSilenceTest {
    private val fixture = JSONObject(javaClass.classLoader!!.getResourceAsStream("fixtures/console-silence.json")!!
        .bufferedReader().use { it.readText() })

    private fun cases(group: String) = fixture.getJSONArray(group).let { array -> (0 until array.length()).map { array.getJSONObject(it) } }
        .also { assertTrue(it.isNotEmpty()) }

    private fun JSONArray.strings() = (0 until length()).map { getString(it) }
    private fun JSONObject.long(key: String) = if (isNull(key)) null else getLong(key)
    private fun JSONObject.text(key: String) = if (isNull(key)) null else getString(key)

    @Test fun silenceCases() {
        for (item in cases("silence")) {
            val silence = ConsoleSilence()
            val steps = item.getJSONArray("steps")
            for (index in 0 until steps.length()) {
                val step = steps.getJSONObject(index)
                val label = "${item.getString("name")} #$index"
                if (step.has("connected")) {
                    silence.connected(step.getLong("connected"))
                    continue
                }
                if (step.has("ended")) {
                    assertEquals(label, step.text("line"), silence.ended(step.getLong("ended")))
                    continue
                }
                val notice = step.text("notice")
                var asked = 0
                val lines = silence.tick(step.getLong("at"),
                    ConsoleSilence.Ages(step.long("received"), step.long("heartbeat"), step.long("picture"))) {
                    asked++
                    notice.takeIf { it != "ok" }
                }
                assertEquals(label, step.getJSONArray("lines").strings(), lines)
                assertEquals(label, if (notice == null) 0 else 1, asked)
                assertEquals(label, step.getLong("poll"), silence.nextPollMs)
            }
        }
    }

    @Test fun addressCases() {
        for (item in cases("addresses")) {
            val choice = NetworkNotice.targets(item.getString("local"), item.getInt("prefix"), item.optBoolean("pointToPoint"),
                item.getString("console"), item.optJSONArray("avoid")?.strings().orEmpty(), item.getInt("round"))
            val expected = when (val expect = item.get("expect")) {
                is JSONArray -> expect.strings()
                else -> expect
            }
            assertEquals(item.getString("name"), expected, when (choice) {
                is NetworkNotice.Choice.Targets -> choice.addresses
                is NetworkNotice.Choice.Refused -> choice.reason.text
            })
        }
    }

    /** Duyurular bekçinin 15 sn'sinden önce biter, düzenli aralık konsolun 20 dakikasının çok altındadır. */
    @Test fun timings() {
        assertTrue(ConsoleSilence.RECOVERY_STEPS.last() < 15_000)
        assertEquals(ConsoleSilence.SILENT_MS, ConsoleSilence.RECOVERY_STEPS.first())
        assertTrue(ConsoleSilence.NOTICE_EVERY_MS * 4 <= 1_200_000)
    }
}
