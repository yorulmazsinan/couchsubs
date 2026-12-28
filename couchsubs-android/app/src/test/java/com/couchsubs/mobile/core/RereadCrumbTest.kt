// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.util.Collections
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Az önce gösterilen satırın sonuna kırıntı okunmuş hali yeni satır sayılmaz (GitHub #1978). Kurallar ortak deneme dosyasından
 * (fixtures/reread-crumb.json, core/Tests/CouchSubsCoreTests/Fixtures kopyası; Mac/iPhone RereadCrumbTests.swift ve Windows
 * RereadCrumbTests.cs aynı dosyayı okur).
 */
class RereadCrumbTest {
    private val fixture = JSONObject(Fixtures.text("reread-crumb.json"))

    private fun JSONArray.objects() = (0 until length()).map { getJSONObject(it) }
    private fun JSONArray.strings() = (0 until length()).map { getString(it) }

    @Test
    fun sharedCases() {
        for (vector in fixture.getJSONArray("cases").objects()) {
            var time = 0L
            val stabilizer = SubtitleStabilizer(clock = { time }, english = vector.optBoolean("english", true))
            for (line in vector.getJSONArray("shown").strings()) {
                time += 500
                stabilizer.feed(line)
                stabilizer.feed(line)
            }
            time += vector.getLong("after")
            assertEquals(vector.getString("name"), vector.getBoolean("crumb"), stabilizer.hasRereadCrumb(vector.getString("read")))
        }
    }

    @Test
    fun lastTokenIsDropped() {
        val place = TextBox(0.3, 0.8, 0.7, 0.84)
        val below = TextBox(0.4, 0.86, 0.6, 0.9)
        val clean = listOf(TextLine("Get down!", place))
        assertEquals(clean, Reading(listOf(TextLine("Get down! 71", place))).withoutLastToken().lines)
        assertEquals(clean, Reading(listOf(TextLine("Get down!", place), TextLine("71", below))).withoutLastToken().lines)
        assertTrue(Reading.Empty.withoutLastToken().lines.isEmpty())
    }

    /** Günlükteki sıralar hattan geçer: her adımdaki satırlar bir sonraki adıma dek 100 ms arayla okunur. */
    @Test
    fun sequencesThroughThePipeline() {
        for (sequence in fixture.getJSONArray("sequences").objects()) {
            val steps = sequence.getJSONArray("steps").objects().map { step ->
                step.getLong("at") to Reading(step.getJSONArray("lines").objects().map { line ->
                    val box = line.getJSONArray("box")
                    TextLine(line.getString("text"), TextBox(box.getDouble(0), box.getDouble(1), box.getDouble(2), box.getDouble(3)))
                })
            }
            for (hold in listOf(false, true)) {
                assertEquals("${sequence.getString("name")}, bekletme $hold", sequence.getJSONArray("requested").strings(), requested(steps, hold))
            }
        }
    }

    private fun requested(steps: List<Pair<Long, Reading>>, hold: Boolean): List<String> {
        val executor = Executors.newSingleThreadExecutor()
        val requested = Collections.synchronizedList(mutableListOf<String>())
        val translator = object : TextTranslator {
            override fun translate(text: String): String {
                requested.add(text)
                return "TR: $text"
            }
        }
        val sender = object : SubtitleSender {
            override fun sendSubtitle(text: String, durationMs: Int, box: TextBox?, replaces: Boolean) {}
            override fun clear() {}
        }
        var time = 0L
        val pipeline = SubtitlePipeline(translator, sender, { time }, executor).also { it.holdReadings = hold }
        try {
            while (time < steps.last().first + 2000) {
                pipeline.process(steps.last { it.first <= time }.second, TextBox(0.0, 0.0, 1.0, 1.0))
                executor.submit {}.get(5, TimeUnit.SECONDS)
                time += 100
            }
            return requested.toList()
        } finally {
            executor.shutdownNow()
        }
    }
}
