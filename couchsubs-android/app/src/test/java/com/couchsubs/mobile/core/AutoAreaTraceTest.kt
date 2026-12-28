// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.io.File
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Otomatik ekran yazısı alanlarının yeri günlükte ([AutoAreaTrace]; CS-HHF85X). Ortak deneme dosyası auto-area-trace.json
 * (core/Tests/CouchSubsCoreTests/Fixtures'taki ile aynı); Mac/iPhone (AutoAreaTraceTests.swift) ve Windows
 * (AutoAreaTraceTests.cs) aynı dosyayı okur.
 */
class AutoAreaTraceTest {
    private val directory: File = generateSequence(File(System.getProperty("user.dir")!!).absoluteFile) { it.parentFile }
        .map { File(it, "testdata/frames") }
        .first { File(it, "frames.json").isFile }
    private val text = javaClass.getResource("/fixtures/auto-area-trace.json")!!.readText()

    private fun JSONArray.objects() = (0 until length()).map { getJSONObject(it) }
    private fun region(v: JSONArray) = CropRegion(v.getDouble(1), v.getDouble(3), v.getDouble(0), v.getDouble(2))
    private fun box(v: JSONArray) = TextBox(v.getDouble(0), v.getDouble(1), v.getDouble(2), v.getDouble(3))
    private fun JSONObject.line(): String? = if (isNull("line")) null else getString("line")

    @Test
    fun fixture() {
        assertEquals(File(directory, "../../core/Tests/CouchSubsCoreTests/Fixtures/auto-area-trace.json").readText(), text)
        val root = JSONObject(text)
        for (item in root.getJSONArray("places").objects()) {
            val places = item.getJSONArray("areas").objects().map { AutoAreaTrace.Place(region(it.getJSONArray("region")), it.getInt("left")) }
            assertEquals(item.getString("text"), AutoAreaTrace.places(places, item.getInt("rejected")))
        }
        for (item in root.getJSONArray("cuts").objects()) {
            val lines = item.getJSONArray("lines").objects().map { TextLine(it.getString("text"), box(it.getJSONArray("box"))) }
            assertEquals(item.getString("name"), item.line(), AutoAreaTrace.cutLine(region(item.getJSONArray("region")), lines))
        }
        for (item in root.getJSONArray("rejects").objects()) {
            val ages = item.getJSONArray("ages").let { list -> (0 until list.length()).map { list.getLong(it) } }
            assertEquals(item.line(), AutoAreaTrace.rejectLine(region(item.getJSONArray("region")), ages))
        }
        for (item in root.getJSONArray("left").objects()) {
            val rejected = item.getJSONArray("rejected").let { list -> (0 until list.length()).map { list.getJSONArray(it).getInt(0) to list.getJSONArray(it).getInt(1) } }
            assertEquals(item.getString("name"), item.getInt("count"),
                AutoAreaTrace.leftRejected(region(item.getJSONArray("region"))) { column, row -> (column to row) in rejected })
        }
    }

    @Test
    fun areaLineIsWrittenAgainOnlyWhenRejectedTilesAppearOnTheLeft() {
        val log = AutoAreaLog()
        val card = CropRegion(0.36, 0.61, 0.59, 0.84)
        val moved = CropRegion(0.4, 0.61, 0.59, 0.84)
        assertEquals("otomatik ekran yazısı: 1 alan (x 0,59-0,84 y 0,36-0,61)", log.line(1, false, false, 0, listOf(AutoAreaTrace.Place(card))))
        assertNull(log.line(1, false, false, 9_000, listOf(AutoAreaTrace.Place(moved))))
        assertEquals("otomatik ekran yazısı: 1 alan (x 0,59-0,84 y 0,36-0,61, solda 3 ret), reddedilmiş karo 5",
            log.line(1, false, false, 10_000, listOf(AutoAreaTrace.Place(card, 3)), 5))
    }

    /** Gerçek karelerle: kart değiştikten 300 ms sonra gelen ret günlüğe yazılıyor. */
    @Test
    fun lateRejectIsLogged() {
        val frames = listOf("dimez", "casa").map(::load)
        val log = mutableListOf<String>()
        val detector = ScreenTextDetector()
        detector.onLog = { log.add(it) }
        val subtitle = CropRegion(0.72, 0.97, 0.14, 0.86)
        var card = emptyList<String>()
        for (now in 0L..2_500L step 100) {
            val frame = frames[if (now <= 1_500) 0 else 1]
            val areas = detector.update(detector.sample(frame.width, frame.height, frame.luma), listOf(subtitle), now, subtitle)
            if (now == 1_500L) card = areas.filter { it.region.left > 0.4 && it.region.right < 0.9 && it.region.bottom < 0.7 }.map { it.id }
            if (now == 1_800L) card.forEach { detector.rejected(it) }
        }
        assertTrue(card.isNotEmpty())
        assertTrue(log.joinToString("\n"), log.any { it.startsWith("otomatik alan x ") && it.contains("reddedildi, son 1 sn'de değişen karo") })
        assertTrue(log.joinToString("\n"), log.any { it.startsWith("otomatik ekran yazısı: ") && it.contains("(x 0,") })
    }

    private class Frame(val width: Int, val height: Int, val luma: (Int, Int) -> Int)

    /** Kareyi masaüstü JDK'nın ImageIO'suyla okur; çözücünün sınırlı aralık (16-235) Y düzlemi. */
    private fun load(name: String): Frame {
        val image = Class.forName("javax.imageio.ImageIO").getMethod("read", File::class.java).invoke(null, File(directory, "gta6-1717-kart-$name.jpg"))
        val type = image.javaClass
        val width = type.getMethod("getWidth").invoke(image) as Int
        val height = type.getMethod("getHeight").invoke(image) as Int
        val rgb = type.getMethod("getRGB", Int::class.java, Int::class.java, Int::class.java, Int::class.java, IntArray::class.java,
            Int::class.java, Int::class.java).invoke(image, 0, 0, width, height, null, 0, width) as IntArray
        return Frame(width, height) { x, y ->
            val c = rgb[y * width + x]
            16 + (299 * ((c shr 16) and 0xff) + 587 * ((c shr 8) and 0xff) + 114 * (c and 0xff)) / 1000 * 219 / 255
        }
    }
}
