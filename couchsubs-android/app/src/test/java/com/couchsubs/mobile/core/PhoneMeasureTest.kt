// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * #1862 (CS-XHEUAW, Android beta.137, karanlık oda): elde duran GTA 6 telefonunun çevirisi birkaç saniyede bir gidip
 * geliyordu; arama telefonu buluyor ama kısa ölçüyor, başka yerdeymiş gibi sayılıp kapatılıyordu. Ortak deneme dosyası
 * fixtures/phone-measure.json (core/Tests/CouchSubsCoreTests/Fixtures ile aynı; Mac/iPhone PhoneMeasureTests.swift, Windows
 * PhoneMeasureTests.cs aynı durumları koşar).
 */
class PhoneMeasureTest {
    private val vectors = JSONObject(Fixtures.text("phone-measure.json"))
    private val frames = GamePhoneFirstSightingTest()

    private fun objects(parent: JSONObject, key: String) = parent.getJSONArray(key).let { array ->
        (0 until array.length()).map { array.getJSONObject(it) }
    }
    private fun texts(parent: JSONObject, key: String) = parent.optJSONArray(key)?.let { array ->
        (0 until array.length()).map { array.getString(it) }
    }.orEmpty()
    private fun doubles(array: JSONArray) = (0 until array.length()).map { array.getDouble(it) }
    private fun pose(item: JSONObject, key: String): GamePhoneGeometry.Pose? =
        item.optJSONArray(key)?.let(::doubles)?.let { GamePhoneGeometry.Pose(it[0], it[1], it[2], it[3]) }
    private fun number(item: JSONObject, key: String): Int? = if (!item.has(key) || item.isNull(key)) null else item.getInt(key)
    private val scenes = vectors.getJSONObject("scenes").let { all ->
        all.keys().asSequence().associateWith { doubles(all.getJSONArray(it)).toDoubleArray() }
    }

    @Test
    fun shortMeasureIsInsideThePhone() {
        for (item in objects(vectors, "within")) {
            assertEquals(item.getString("name"), item.getBoolean("within"),
                GamePhoneGeometry.within(pose(item, "inner")!!, pose(item, "outer")!!))
        }
    }

    @Test
    fun sceneLikeness() {
        for (item in objects(vectors, "likeness")) {
            val name = item.getString("name")
            val recorded = scenes.getValue(item.getString("recorded"))
            val current = scenes.getValue(item.getString("current"))
            assertEquals(name, item.getString("likeness").uppercase(java.util.Locale.ROOT), PhoneScene.likeness(recorded, current).name)
            assertEquals(name, item.getString("likeness") != "different", PhoneScene.same(recorded, current))
            assertEquals(name, item.getDouble("correlation"), PhoneScene.correlation(recorded, current), 0.001)
        }
    }

    /** İzleyici: kısa ölçü telefonu kapatmaz ve yerini bozmaz, telefon indirilince her zamanki sürede kapanır. */
    @Test
    fun shortMeasureNeverClosesAPhoneStandingStill() {
        for (sequence in objects(vectors, "sequences")) {
            val name = sequence.getString("name")
            var next: Pair<GamePhoneGeometry.Pose, Boolean>? = null
            val tracker = GamePhoneTracker.sighting { next }.apply { scenes = true }
            val log = mutableListOf<String>()
            tracker.onLog = { log.add(it) }
            var opened: Int? = null
            var closed: Int? = null
            var reopened: Int? = null
            var gone: Boolean? = null
            var last: GamePhoneGeometry.Pose? = null
            objects(sequence, "samples").forEachIndexed { index, sample ->
                val frame = frames.load(sample.getString("frame"), "none", sample.optJSONArray("cover")?.let(::doubles))
                next = pose(sample, "pose")?.let { it to sample.optBoolean("strict", true) }
                last = tracker.sample(frame, sample.getLong("t")).pose
                if (last != null) {
                    if (opened == null) opened = index else if (closed != null && reopened == null) reopened = index
                } else if (opened != null && closed == null) {
                    closed = index
                    gone = tracker.gone
                }
            }
            assertEquals("$name: açılış $log", number(sequence, "opensAt"), opened)
            assertEquals("$name: kapanış $log", number(sequence, "closesAt"), closed)
            assertEquals("$name: yeniden açılış $log", number(sequence, "reopensAt"), reopened)
            if (sequence.has("gone")) assertEquals("$name: gone", sequence.getBoolean("gone"), gone)
            assertEquals("$name: gösterilen yer", pose(sequence, "pose"), last)
            for (part in texts(sequence, "log")) assertTrue("$name: günlükte yok: $part $log", log.any { part in it })
            for (part in texts(sequence, "noLog")) assertFalse("$name: günlükte var: $part $log", log.any { part in it })
        }
    }

    /** Altyazı hattının kendi takibi izleyiciyle aynı karara bağlı: telefonun satırları altyazıya sızmaz. */
    @Test
    fun subtitlePipelineKeepsThePhoneByItsScene() {
        for (sequence in objects(vectors, "keeper")) {
            val name = sequence.getString("name")
            val keeper = PhoneSceneKeeper()
            var shown: ScreenPhoneCard.Handset? = null
            var misses = 0
            var t = 0L
            var step = 0
            for (item in objects(sequence, "steps")) {
                val found = pose(item, "found")?.let { ScreenPhoneCard.Handset(it, 16.0 / 9) }
                val measured = scenes.getValue(item.getString("scene"))
                repeat(item.optInt("repeat", 1)) {
                    val scene = keeper.observe(found?.pose, shown?.pose, t) { measured }
                    val (next, count) = SubtitlePipeline.heldPhone(if (scene.misread) shown else found, shown, misses, scene.holds)
                    shown = next
                    misses = count
                    step++
                    assertEquals("$name: $step. arama", item.getBoolean("open"), shown != null)
                    assertEquals("$name: $step. arama, yer", pose(item, "pose"), shown?.pose)
                    t += GamePhoneTracker.INTERVAL_MS
                }
            }
        }
    }

    @Test
    fun unchangedPictureWaitsLongerBeforeAnEmptyReadingClearsIt() {
        for (item in objects(vectors, "empties")) {
            val likeness = if (item.isNull("likeness")) null
                else PhoneScene.Likeness.valueOf(item.getString("likeness").uppercase(java.util.Locale.ROOT))
            assertEquals(item.getInt("turns"), PhoneSteady.emptyTurns(likeness))
        }
    }

    @Test
    fun closeAndReopenLinesSayWhy() {
        for (item in objects(vectors, "closed")) {
            assertEquals(item.getString("text"), PhoneTrace.closed(item.getLong("ms"), item.getInt("misses"), item.getInt("strays"),
                item.getDouble("shift"), if (item.isNull("scene")) null else item.getDouble("scene")))
        }
        for (item in objects(vectors, "reopened")) {
            assertEquals(item.getString("text"), PhoneTrace.reopened(item.getLong("ms"), item.getInt("count")))
        }
        for (item in objects(vectors, "misread")) assertEquals(item.getString("text"), PhoneTrace.misread(item.getDouble("share")))
    }
}
