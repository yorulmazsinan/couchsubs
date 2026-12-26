// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.io.File
import kotlin.math.ceil
import kotlin.math.floor
import kotlin.math.pow
import kotlin.math.roundToInt
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * #1385 (Xbox, GTA 6 "PASSION B.C." kitabı): elde tutulan kitabın sayfası telefon sanılıyor, sayfanın yazısı okuma
 * panelindeki aynı metinle üst üste çevriliyor, panel kaydırılınca çeviriler geç geliyordu. Gerçek kareler ve beklenenler
 * testdata/frames/ocr/printed-page.json; Mac/iPhone (PrintedPageTests.swift) ve Windows (PrintedPageTests.cs) aynı dosyayı
 * okur. Parlaklık Android'in Y düzlemi gibi sınırlı aralıkta (16–235) verilir.
 */
class PrintedPageTest {
    private val directory: File = generateSequence(File(System.getProperty("user.dir")!!).absoluteFile) { it.parentFile }
        .map { File(it, "testdata/frames") }
        .first { File(it, "frames.json").isFile }

    private val fixture = json("ocr/printed-page.json")
    private val gammas = values(fixture.getJSONArray("gammas"))
    private val passMs = fixture.getLong("passMs")

    private fun json(path: String) = JSONObject(File(directory, path).readText())

    private fun values(array: JSONArray) = DoubleArray(array.length()) { array.getDouble(it) }

    private fun texts(array: JSONArray) = (0 until array.length()).map { array.getString(it) }

    private fun objects(array: JSONArray) = (0 until array.length()).map { array.getJSONObject(it) }

    private fun box(v: DoubleArray) = TextBox(v[0], v[1], v[2], v[3])

    private fun region(v: DoubleArray) = CropRegion(v[1], v[3], v[0], v[2])

    private fun reading(lines: JSONArray) = Reading(objects(lines).map { line ->
        TextLine(line.getString("text"), line.optJSONArray("box")?.let { box(values(it)) },
            words = line.optJSONArray("words")?.let { words ->
                objects(words).map { TextWord(it.getString("text"), box(values(it.getJSONArray("box")))) }
            },
            confidence = if (line.has("confidence")) line.getDouble("confidence").toFloat() else null)
    })

    private class Picture(val rgb: IntArray, val width: Int, val height: Int) {
        val gray = GrayFrame(ByteArray(rgb.size) { i ->
            val c = rgb[i]
            (16 + (299 * ((c shr 16) and 0xff) + 587 * ((c shr 8) and 0xff) + 114 * (c and 0xff)) / 1000 * 219 / 255).toByte()
        }, width, height)
        val color: (Int, Int) -> Int = { x, y -> rgb[y * width + x] }
    }

    /** Kare (masaüstü JDK'nın ImageIO'suyla); [gamma] 1 değilse her kanal 255 * (v / 255)^gamma (koyu akış). */
    private fun load(file: String, gamma: Double = 1.0): Picture {
        val buffered = Class.forName("javax.imageio.ImageIO").getMethod("read", File::class.java).invoke(null, File(directory, file))
        val type = buffered.javaClass
        val width = type.getMethod("getWidth").invoke(buffered) as Int
        val height = type.getMethod("getHeight").invoke(buffered) as Int
        val rgb = type.getMethod("getRGB", Int::class.java, Int::class.java, Int::class.java, Int::class.java, IntArray::class.java,
            Int::class.java, Int::class.java).invoke(buffered, 0, 0, width, height, null, 0, width) as IntArray
        val table = IntArray(256) { (255 * (it / 255.0).pow(gamma)).roundToInt() }
        for (i in rgb.indices) {
            val c = rgb[i]
            rgb[i] = (table[(c shr 16) and 0xff] shl 16) or (table[(c shr 8) and 0xff] shl 8) or table[c and 0xff]
        }
        return Picture(rgb, width, height)
    }

    private fun crop(source: Picture, region: CropRegion): Picture {
        val x0 = floor(source.width * region.left).toInt().coerceIn(0, source.width)
        val x1 = ceil(source.width * region.right).toInt().coerceIn(0, source.width)
        val y0 = floor(source.height * region.top).toInt().coerceIn(0, source.height)
        val y1 = ceil(source.height * region.bottom).toInt().coerceIn(0, source.height)
        val width = x1 - x0
        return Picture(IntArray(width * (y1 - y0)) { i -> source.rgb[(y0 + i / width) * source.width + x0 + i % width] }, width, y1 - y0)
    }

    private fun detect(picture: Picture): Pair<ScreenTextDetector, List<ExtraArea>> {
        val detector = ScreenTextDetector { 0L }
        val subtitle = region(values(fixture.getJSONArray("subtitle")))
        var areas = emptyList<ExtraArea>()
        for (step in 0 until fixture.getInt("samples")) {
            areas = detector.update(detector.sample(picture.width, picture.height) { x, y -> picture.gray.at(x, y) }, emptyList(),
                1_000L + step * ScreenTextDetector.SAMPLE_GAP_MS, subtitle)
        }
        return detector to areas
    }

    private fun describe(areas: List<ExtraArea>) =
        areas.joinToString(" ") { "[%.3f %.3f %.3f %.3f]".format(it.region.left, it.region.top, it.region.right, it.region.bottom) }

    private fun boxes(item: JSONObject) = item.keys().asSequence().map { it to values(item.getJSONArray(it)) }.toList()

    /** Sayfa bulunur, alan olmaz; panel alan olur; ekran kâğıt kartı, sayfa telefon sayılmaz. */
    @Test
    fun bookPageIsFoundAndLeavesOnlyThePanel() {
        val failures = mutableListOf<String>()
        for (book in objects(fixture.getJSONArray("books"))) for (gamma in gammas) {
            val file = book.getString("file")
            val name = "$file gama $gamma"
            val picture = load(file, gamma)
            val (detector, areas) = detect(picture)
            for ((text, b) in boxes(book.getJSONObject("onPage"))) {
                if (!detector.onPage(box(b))) failures.add("$name: \"$text\" sayfada değil")
                val x = (b[0] + b[2]) / 2
                val y = (b[1] + b[3]) / 2
                if (areas.any { x > it.region.left && x < it.region.right && y > it.region.top && y < it.region.bottom }) {
                    failures.add("$name: \"$text\" bir alanda: ${describe(areas)}")
                }
            }
            for ((text, b) in boxes(book.getJSONObject("covered"))) {
                if (areas.none { a ->
                        a.region.left <= b[0] + 0.005 && a.region.top <= b[1] + 0.005 &&
                            a.region.right >= b[2] - 0.005 && a.region.bottom >= b[3] - 0.005
                    }) failures.add("$name: \"$text\" hiçbir alanda değil: ${describe(areas)}")
            }
            if (book.has("menu") && book.getBoolean("menu") != detector.menu) failures.add("$name: menü ${detector.menu}")
            if (detector.paperCardSeen) failures.add("$name: kâğıt kartı")
            GamePhoneGeometry.locate(GamePhoneFirstSightingTest.Picture(picture.width, picture.height, picture.rgb))?.let {
                if (GamePhoneTracker.plausible(it.bounds, picture.width, picture.height)) failures.add("$name: telefon")
            }
        }
        assertTrue(failures.joinToString("\n"), failures.isEmpty())
    }

    /** Elde tutulan kitap karanlıkta ve titrerken de telefon sayılmaz (kenarları ve ortadaki cilt payı kasaya benziyor). */
    @Test
    fun bookIsNeverAPhone() {
        val failures = mutableListOf<String>()
        val frames = GamePhoneFirstSightingTest()
        val phone = fixture.getJSONObject("phone")
        val shifts = values(phone.getJSONArray("shifts"))
        for (book in objects(fixture.getJSONArray("books"))) for (transform in texts(phone.getJSONArray("transforms"))) {
            val name = book.getString("file").removeSuffix(".jpg")
            for (dx in shifts) for (dy in shifts) {
                if (GamePhoneGeometry.locate(frames.load(name, transform, shift = listOf(dx, dy))) != null) failures.add("$name $transform $dx $dy")
            }
        }
        assertTrue(failures.joinToString("\n"), failures.isEmpty())
    }

    @Test
    fun otherFramesHaveNoPage() {
        val failures = mutableListOf<String>()
        val columns = ScreenTextDetector.COLUMNS.toDouble()
        val rows = ScreenTextDetector.ROWS.toDouble()
        for (file in texts(fixture.getJSONArray("noPage"))) for (gamma in gammas) {
            val detector = detect(load(file, gamma)).first
            val tiles = (0 until ScreenTextDetector.COLUMNS * ScreenTextDetector.ROWS).count { tile ->
                val x = tile % ScreenTextDetector.COLUMNS
                val y = tile / ScreenTextDetector.COLUMNS
                detector.onPage(TextBox(x / columns, y / rows, (x + 1) / columns, (y + 1) / rows))
            }
            if (tiles > 0) failures.add("$file gama $gamma: $tiles sayfa karosu")
        }
        assertTrue(failures.joinToString("\n"), failures.isEmpty())
    }

    /** Kayıtlı okumalarda sayfanın satırları tam olarak atılanlar; panelin ve tuş çubuğunun satırları kalır. */
    @Test
    fun recordedPageLinesMatchPixels() {
        for (book in objects(fixture.getJSONArray("books"))) {
            val id = book.getString("file").removeSuffix(".jpg")
            val subtitles = json("ocr/$id.json")
            val whole = json("ocr/screen/$id.json")
            for (gamma in gammas) {
                val picture = load("$id.jpg", gamma)
                val detector = detect(picture).first
                fun dropped(lines: JSONArray, place: DoubleArray) =
                    PrintedPage.split(reading(lines), box(place), detector::onPage, InkTone.pageSampler(crop(picture, region(place)).gray)).second.map { it.text }
                fun page(recorded: JSONObject) = objects(recorded.getJSONArray("lines")).filter { it.optBoolean("page", false) }.map { it.getString("text") }
                assertEquals("$id gama $gamma: altyazı alanı", page(subtitles),
                    dropped(subtitles.getJSONArray("lines"), values(subtitles.getJSONArray("region"))))
                assertEquals("$id gama $gamma: bütün kare", page(whole),
                    dropped(whole.getJSONArray("lines"), doubleArrayOf(0.0, 0.0, 1.0, 1.0)))
            }
        }
    }

    /** Sayfanın önündeki açık renkli yazı kalır; koyu yazılı satırın hemen altındaki belirsiz satır da sayfanındır. */
    @Test
    fun lightTextOverThePageStays() {
        val lines = listOf("koyu bir", "koyu iki", "belirsiz", "açık")
            .mapIndexed { i, text -> TextLine(text, TextBox(0.1, 0.1 * i, 0.5, 0.1 * i + 0.05)) }
        val ink = { box: TextBox -> when ((box.top * 10).roundToInt()) { 0, 1 -> true; 2 -> null; else -> false } }
        val place = TextBox(0.0, 0.0, 1.0, 1.0)
        val (kept, dropped) = PrintedPage.split(Reading(lines), place, { true }, ink)
        assertEquals(listOf("koyu bir", "koyu iki", "belirsiz"), dropped.map { it.text })
        assertEquals(listOf("açık"), kept.lines.map { it.text })
        assertTrue(PrintedPage.split(Reading(lines.drop(2)), place, { true }, ink).second.isEmpty())
        assertTrue(PrintedPage.split(Reading(lines), place, { false }, ink).second.isEmpty())
    }

    @Test
    fun fadedEdgeLines() {
        for (faded in objects(fixture.getJSONArray("faded"))) {
            val id = faded.getString("screen")
            val only = if (faded.has("area")) faded.getString("area") else null
            for (gamma in gammas) {
                val picture = load("$id.jpg", gamma)
                val found = objects(json("ocr/screen/$id.json").getJSONArray("areas"))
                    .filter { only == null || it.getString("id") == only }.flatMap { area ->
                        val part = crop(picture, region(values(area.getJSONArray("region"))))
                        val lines = reading(area.getJSONArray("lines")).lines
                        FadedEdge.lines(lines, part.width.toDouble() / part.height, FadedEdge.sampler(part.gray)).sorted().map { lines[it].text }
                    }
                assertEquals("$id $only gama $gamma", texts(faded.getJSONArray("lines")), found)
            }
        }
    }

    private class Tv : RegionSender {
        private val shown = LinkedHashMap<String, List<String>>()
        override fun sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?) = sendRegion(id, text, box, lineHeight, null, null)
        override fun sendRegion(
            id: String, text: String, box: TextBox?, lineHeight: Double?, icons: List<IconPlacement>?, blocks: List<ScreenTranslation.Item>?,
        ) {
            if (text.isEmpty()) shown.remove(id) else shown[id] = blocks.orEmpty().map { it.source }
        }
        override fun clearRegions() = shown.clear()
        fun sources() = shown.values.flatten().sorted()
    }

    private fun offer(area: ExtraArea, picture: Picture): Pair<ExtraArea, RegionWatcher.Crop> {
        val part = crop(picture, area.region)
        return area to RegionWatcher.Crop(area.id, ByteArray(RegionSignature.WIDTH * RegionSignature.HEIGHT) { 1 },
            part.gray, part.color, picture.gray, picture.color)
    }

    /** Hazır alanlar sayfanın kenarını da okur; yalnız tuş çubuğu çizilir. */
    @Test
    fun onlyTheButtonsAreDrawnBesideThePage() {
        for (buttons in objects(fixture.getJSONArray("buttons"))) {
            val id = buttons.getString("screen")
            val readings = objects(json("ocr/screen/$id.json").getJSONArray("presets")).associate { it.getString("id") to reading(it.getJSONArray("lines")) }
            for (gamma in gammas) {
                val picture = load("$id.jpg", gamma)
                val detector = detect(picture).first
                val tv = Tv()
                var clock = 0L
                var requests = 0
                val watcher = RegionWatcher({ readings[it.pixels as String] ?: Reading.Empty }, { "çeviri ${++requests}" }, tv, passMs, { clock })
                watcher.rereadsEveryPass = true
                watcher.translatesUiCommands = true
                watcher.onPage = detector::onPage
                val presets = GameAreaPresets.areas("GTA 6")
                assertEquals(readings.keys, presets.map { it.id }.toSet())
                repeat(4) {
                    val offered = presets.map { offer(it, picture) }
                    watcher.pass(offered.map { it.first.id }.toSet(), offered)
                    clock += passMs
                }
                assertEquals("$id gama $gamma", texts(buttons.getJSONArray("drawn")).sorted(), tv.sources())
            }
        }
    }

    /** Panel açık, kaydırılmış, yeniden başta: her paragraf kendi yerinde; dönülen paragraf motora gitmeden çizilir. */
    @Test
    fun panelParagraphsAreDrawnOnceAndRememberedWhenScrolled() {
        val readings = HashMap<String, Reading>()
        val requests = mutableListOf<String>()
        val tv = Tv()
        var clock = 0L
        val watcher = RegionWatcher({ readings.remove(it.pixels as String) ?: Reading.Empty },
            { requests.add(it); "çeviri ${requests.size}" }, tv, passMs, { clock })
        watcher.rereadsEveryPass = true
        watcher.translatesUiCommands = true
        for ((index, step) in objects(fixture.getJSONArray("flow")).withIndex()) {
            val id = step.getString("screen")
            val picture = load("$id.jpg")
            val drawn = texts(step.getJSONArray("drawn")).sorted()
            val before = requests.size
            var complete: Int? = null
            for (pass in 1..step.getInt("passes")) {
                val offered = objects(json("ocr/screen/$id.json").getJSONArray("areas")).map { area ->
                    readings[area.getString("id")] = reading(area.getJSONArray("lines"))
                    offer(ExtraArea(id = area.getString("id"), name = "Screen text", region = region(values(area.getJSONArray("region"))), auto = true), picture)
                }
                watcher.pass(offered.map { it.first.id }.toSet(), offered)
                assertTrue("her alan bir kez okunmalı", readings.isEmpty())
                clock += passMs
                if (complete == null && tv.sources() == drawn) complete = pass
            }
            val name = "${index + 1}. adım ($id)"
            assertEquals(name, drawn, tv.sources())
            assertTrue("$name: $complete. turda tamamlandı", (complete ?: Int.MAX_VALUE) <= step.getInt("by"))
            assertEquals("$name: ${requests.drop(before)}", step.getInt("requests"), requests.size - before)
        }
    }

    @Test
    fun textRules() {
        for (item in objects(fixture.getJSONArray("flat"))) {
            val boxes = item.getJSONArray("boxes")
            val lines = (0 until boxes.length()).map { TextLine("bir satır yazı", box(values(boxes.getJSONArray(it)))) }
            assertEquals(item.getString("about"), item.getBoolean("flat"), RegionWatcher.isFlat(lines, item.getDouble("aspect")))
        }
        for (item in objects(fixture.getJSONArray("article"))) {
            val text = item.getString("text")
            assertEquals(text, item.getBoolean("expected"), ButtonIcons.isArticle(text.split(" ").map { TextWord(it, TextBox(0.0, 0.0, 0.1, 0.1)) }))
        }
        for (item in objects(fixture.getJSONArray("garbled"))) {
            assertEquals(item.getString("text"), item.getBoolean("expected"), ScreenTextNoise.isGarbled(TextLine(item.getString("text"))))
        }
        for (item in objects(fixture.getJSONArray("sameParagraph"))) {
            assertEquals("${item.getString("a")} / ${item.getString("b")}", item.getBoolean("same"),
                TextMatch.isSameParagraph(item.getString("a"), item.getString("b")))
        }
        for (item in objects(fixture.getJSONArray("scrolled"))) {
            fun blocks(name: String) = objects(item.getJSONArray(name)).map {
                ScreenLock.Block(TextMatch.normalize(it.getString("text")), TextBox(0.02, it.getDouble("top"), 0.25, it.getDouble("bottom")))
            }
            assertEquals(item.getString("about"), item.getBoolean("scrolled"), ScreenLock.scrolled(blocks("old"), blocks("new")))
        }
    }
}
