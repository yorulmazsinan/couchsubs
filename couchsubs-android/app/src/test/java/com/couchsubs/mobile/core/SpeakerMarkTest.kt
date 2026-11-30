// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * Satır başındaki konuşma işaretinin okunuşu ("II Let's go.") atılır, aynı repliğin iki okunuşu (işaretli/işaretsiz,
 * adlı/adsız) birbirinin yerine geçip TV'de sürekli yeniden çizilmez (GitHub #1443, GTA 6). Kurallar ortak deneme dosyasından
 * (fixtures/speaker-mark.json, core/Tests/CouchSubsCoreTests/Fixtures kopyası; Mac SpeakerMarkTests.swift ve Windows
 * SpeakerMarkTests.cs aynı dosyayı okur).
 */
class SpeakerMarkTest {
    private val root = JSONObject(Fixtures.text("speaker-mark.json"))

    private fun objects(name: String) = root.getJSONArray(name).let { array -> (0 until array.length()).map { array.getJSONObject(it) } }

    private fun strings(array: JSONArray) = (0 until array.length()).map { array.getString(it) }

    @Test fun cleanDropsLeadingMark() {
        for (vector in objects("clean")) assertEquals(vector.getString("in"), vector.getString("out"), OcrNoise.clean(vector.getString("in")))
    }

    @Test fun joinedRowDropsLeadingMark() {
        for (vector in objects("joined")) {
            assertEquals(vector.getString("in"), vector.getString("out"), OcrNoise.withoutLeadingMark(vector.getString("in")))
        }
    }

    @Test fun joiningRowsKeepsMarkOutOfSentence() {
        val reading = Reading(listOf(TextLine("II", TextBox(0.10, 0.80, 0.12, 0.85)), TextLine("Let's go.", TextBox(0.13, 0.80, 0.30, 0.85))))
        assertEquals(listOf("Let's go."), reading.withoutOcrNoise().joiningRows().withoutLeadingMarks().lines.map { it.text })
    }

    @Test fun poolRejectsMarkedLine() {
        for (vector in objects("pool")) {
            val text = vector.getString("text")
            assertEquals(text, vector.getBoolean("accepts"), LinePool.accepts(text))
        }
    }

    @Test fun variantsDoNotReplaceEachOther() {
        for (vector in objects("stabilizer")) {
            var time = 0L
            val stabilizer = SubtitleStabilizer(clock = { time })
            val actions = mutableListOf<String>()
            for (read in strings(vector.getJSONArray("reads"))) {
                val action = stabilizer.feed(read)
                if (action.kind != StabilizerKind.NONE) actions.add("${action.kind.name.lowercase()}: ${action.text ?: ""}")
                time += 100
            }
            assertEquals(vector.getString("name"), strings(vector.getJSONArray("actions")), actions)
        }
    }
}
