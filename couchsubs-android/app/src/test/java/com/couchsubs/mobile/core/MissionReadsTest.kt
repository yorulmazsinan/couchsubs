// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.util.Collections
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Test

/**
 * Görev satırı ilk okunuşundan altyazıdan ayrıdır; yarım ve bozuk okunuşları yeni altyazı olmaz (GitHub #1978). Kurallar
 * ortak deneme dosyasından (fixtures/mission-reads.json, core/Tests/CouchSubsCoreTests/Fixtures kopyası; Mac/iPhone
 * MissionReadsTests.swift ve Windows MissionReadsTests.cs aynı dosyayı okur).
 */
class MissionReadsTest {
    private val fixture = JSONObject(Fixtures.text("mission-reads.json"))

    private fun JSONArray.objects() = (0 until length()).map { getJSONObject(it) }
    private fun JSONArray.strings() = (0 until length()).map { getString(it) }

    @Test
    fun objectiveShape() {
        for (vector in fixture.getJSONArray("opens").objects()) {
            val text = vector.getString("text")
            assertEquals(text, vector.getBoolean("opens"), MissionLine.opensObjective(text))
        }
    }

    @Test
    fun boxOnlyMovesToFullerReads() {
        for (vector in fixture.getJSONArray("box").objects()) {
            val shown = mutableListOf<String>()
            for (read in vector.getJSONArray("reads").strings()) {
                if (read != shown.lastOrNull() && MissionLine.updates(shown.lastOrNull() ?: "", read)) shown.add(read)
            }
            assertEquals(vector.getJSONArray("shown").strings(), shown)
        }
    }

    /**
     * Aynı okumalar görev kutusunun okuyucusundan ([RegionWatcher]) geçer: her okunuş yedi kez okunur (kararlı; benzer yeni görev birkaç tur bekler), satır boyu
     * oynar (aynı yazı dünya yazısı sayılıp atılmamalı). Yalnız gösterilenler için çeviri istenir.
     */
    @Test
    fun boxThroughTheWatcher() {
        val regions = object : RegionSender {
            override fun sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?) {}
            override fun clearRegions() {}
        }
        for (vector in fixture.getJSONArray("box").objects()) {
            var current: Reading = Reading.Empty
            var time = 0L
            val requested = mutableListOf<String>()
            val watcher = RegionWatcher({ current }, { requested.add(it); "Çeviri ${requested.size} hazır" }, regions, clock = { time })
            val area = ExtraArea(id = MissionLine.AREA_ID, name = "Mission", region = CropRegion(top = 0.93, bottom = 0.98, left = 0.35, right = 0.65),
                auto = true)
            vector.getJSONArray("reads").strings().forEachIndexed { index, read ->
                val height = if (index % 2 == 0) 0.5 else 0.7
                current = Reading(listOf(TextLine(read, TextBox(0.1, 0.2, 0.9, 0.2 + height))))
                repeat(7) { pass ->
                    val shade = (40 + (index * 7 + pass) % 5 * 45).toByte()
                    watcher.pass(setOf(area.id), listOf(area to RegionWatcher.Crop(Unit,
                        ByteArray(RegionSignature.WIDTH * RegionSignature.HEIGHT) { shade })))
                    time += 500
                }
            }
            assertEquals(vector.getJSONArray("shown").strings(), requested)
        }
    }

    /**
     * Günlükteki sıralar hattan geçer: her adımdaki satırlar bir sonraki adıma dek 100 ms arayla okunur. Görev altyazının
     * yankısı da sayılmaz ([SubtitleEcho] görev kutusunun okumasından atardı).
     */
    @Test
    fun sequencesThroughThePipeline() {
        for (sequence in fixture.getJSONArray("sequences").objects()) {
            val name = sequence.getString("name")
            val mission = if (sequence.isNull("mission")) null else sequence.getBoolean("mission")
            val steps = sequence.getJSONArray("steps").objects().map { step ->
                step.getLong("at") to Reading(step.getJSONArray("lines").objects().map { line ->
                    val box = line.getJSONArray("box")
                    TextLine(line.getString("text"), TextBox(box.getDouble(0), box.getDouble(1), box.getDouble(2), box.getDouble(3)))
                })
            }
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
            val echo = SubtitleEcho { time }
            val regions = mutableListOf<CropRegion?>()
            val pipeline = SubtitlePipeline(translator, sender, { time }, executor)
            pipeline.echo = echo
            pipeline.onMissionChanged = { regions.add(it) }
            try {
                while (time < steps.last().first + 6000) {
                    val reading = steps.last { it.first <= time }.second
                    pipeline.process(reading, TextBox(0.0, 0.0, 1.0, 1.0))
                    executor.submit {}.get(5, TimeUnit.SECONDS)
                    if (mission == true) {
                        for (line in reading.lines) if (line.box!!.top > 0.94) assertFalse("$name: ${line.text}", echo.isEcho(line.text))
                    }
                    time += 100
                }
            } finally {
                executor.shutdownNow()
            }
            assertEquals(name, sequence.getJSONArray("requested").strings(), requested.map { it.replace(Regex("^(Lucia|Staff Member): "), "") })
            if (mission == null) continue
            assertEquals(name, mission, regions.any { it != null })
            // Görev kalkınca bölgesi de kalkar.
            assertNull(name, regions.lastOrNull())
        }
    }
}
