// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.io.File
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.floor
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * GitHub #1897 (Android beta.135, PS5, GTA 6): dükkâna girince solda çıkan koyu bilgi kutusu çevrilmiyordu. Hazır "Help"
 * alanı kutunun üst kenarında bitiyor, kutuyu bulan otomatik bulucu ekranı menü sanıp kutuyu kesik alanlara bölüyordu.
 * Örnekler ortak deneme dosyasından (fixtures/info-box.json; Mac/iPhone InfoBoxTests.swift ve Windows InfoBoxTests.cs
 * aynı): üç gerçek PS5 karesi (testdata/frames, kayıtlı okuma ocr/screen); öteki bütün gerçek karelerde kutu yok.
 */
class InfoBoxTest {
    private val directory: File = generateSequence(File(System.getProperty("user.dir")!!).absoluteFile) { it.parentFile }
        .map { File(it, "testdata/frames") }
        .first { File(it, "frames.json").isFile }

    private val fixture = JSONObject(javaClass.classLoader!!.getResource("fixtures/info-box.json")!!.readText())

    private class Picture(val gray: GrayFrame, val color: (Int, Int) -> Int, val rgb: IntArray, val width: Int, val height: Int) {
        /** Tam aralık parlaklık (Mac/iPhone ve Windows'un gördüğü). */
        val full = { x: Int, y: Int -> gray.at(x, y) }

        /** Çözücünün sınırlı aralık (16-235) Y düzlemi. */
        val limited = { x: Int, y: Int -> 16 + gray.at(x, y) * 219 / 255 }
    }

    private fun picture(rgb: IntArray, width: Int, height: Int): Picture {
        val luma = ByteArray(rgb.size) { i ->
            val c = rgb[i]
            ((299 * ((c shr 16) and 0xff) + 587 * ((c shr 8) and 0xff) + 114 * (c and 0xff)) / 1000).toByte()
        }
        return Picture(GrayFrame(luma, width, height), { x, y -> rgb[y * width + x] }, rgb, width, height)
    }

    /** Kareyi masaüstü JDK'nın ImageIO'suyla okur (CoverInPlaceTest gibi). */
    private fun load(name: String): Picture {
        val buffered = Class.forName("javax.imageio.ImageIO").getMethod("read", File::class.java).invoke(null, File(directory, "$name.jpg"))
        val type = buffered.javaClass
        val width = type.getMethod("getWidth").invoke(buffered) as Int
        val height = type.getMethod("getHeight").invoke(buffered) as Int
        val rgb = type.getMethod("getRGB", Int::class.java, Int::class.java, Int::class.java, Int::class.java, IntArray::class.java,
            Int::class.java, Int::class.java).invoke(buffered, 0, 0, width, height, null, 0, width) as IntArray
        for (i in rgb.indices) rgb[i] = rgb[i] and 0xFFFFFF
        return picture(rgb, width, height)
    }

    private fun crop(source: Picture, region: CropRegion): Picture {
        val x0 = floor(source.width * region.left).toInt().coerceIn(0, source.width)
        val x1 = ceil(source.width * region.right).toInt().coerceIn(0, source.width)
        val y0 = floor(source.height * region.top).toInt().coerceIn(0, source.height)
        val y1 = ceil(source.height * region.bottom).toInt().coerceIn(0, source.height)
        val width = x1 - x0
        return picture(IntArray(width * (y1 - y0)) { i -> source.rgb[(y0 + i / width) * source.width + x0 + i % width] }, width, y1 - y0)
    }

    private fun JSONArray.objects() = (0 until length()).map { getJSONObject(it) }
    private fun JSONArray.strings() = (0 until length()).map { getString(it) }
    private fun box(v: JSONArray) = TextBox(v.getDouble(0), v.getDouble(1), v.getDouble(2), v.getDouble(3))
    private fun region(v: JSONArray) = CropRegion(v.getDouble(1), v.getDouble(3), v.getDouble(0), v.getDouble(2))

    private fun recorded(name: String): List<Pair<ExtraArea, Reading>> =
        JSONObject(File(directory, "ocr/screen/$name.json").readText()).getJSONArray("areas").objects().map { area ->
            val id = area.getString("id")
            ExtraArea(id, "Auto", region(area.getJSONArray("region")), auto = !InfoBox.isBox(id)) to
                Reading(area.getJSONArray("lines").objects().map { line ->
                    TextLine(line.getString("text"), box(line.getJSONArray("box")),
                        words = line.optJSONArray("words")?.objects()?.map { TextWord(it.getString("text"), box(it.getJSONArray("box"))) },
                        confidence = if (line.has("confidence")) line.getDouble("confidence").toFloat() else null)
                })
        }

    private val frames = fixture.getJSONArray("frames").objects()

    /**
     * Kutu üç karede yerinde bulunur; öteki bütün gerçek karelerde (konuşma, telefon, harita, menü, görev kartı, eski ipucu,
     * başka oyunlar) bulunmaz. Çözücünün sınırlı aralık parlaklığıyla da aynı.
     */
    @Test
    fun boxIsFoundOnlyWhereItIs() {
        val tolerance = fixture.getDouble("tolerance")
        val names = directory.listFiles()!!.filter { it.name.endsWith(".jpg") }.map { it.name.removeSuffix(".jpg") }.sorted()
        assertTrue(names.size > 70)
        for (name in names) {
            val image = load(name)
            val shown = frames.firstOrNull { it.getString("frame") == name }
            for (found in listOf(InfoBox.find(image.width, image.height, image.full),
                InfoBox.find(image.width, image.height) { x, y -> InfoBox.full(image.limited(x, y)) })) {
                if (shown == null) {
                    assertNull(name, found)
                    continue
                }
                assertNotNull(name, found)
                val want = box(shown.getJSONArray("box"))
                for ((a, b) in listOf(found!!.left to want.left, found.top to want.top, found.right to want.right, found.bottom to want.bottom)) {
                    assertEquals("$name: $found", b, a, tolerance)
                }
            }
        }
    }

    /**
     * Kutunun bütün yazısı tek grupta, simgesi harf olmadan, Türkçesi kutunun içinde İngilizcesinin yerine çizilir; türü
     * yardımdır.
     */
    @Test
    fun wholeParagraphIsCoveredInsideTheBox() {
        for (shown in frames) {
            val name = shown.getString("frame")
            val image = load(name)
            val (area, reading) = recorded(name).first { InfoBox.isBox(it.first.id) }
            val kind = ScreenTextKind.of(area)
            assertEquals(ScreenTextKind.HELP, kind)
            assertTrue(ScreenTextKind.reads(area) { it == ScreenTextKind.HELP })
            assertFalse(ScreenTextKind.reads(area) { it != ScreenTextKind.HELP })
            val part = crop(image, area.region)
            val made = RegionWatcher.styled(
                RegionWatcher.candidate(reading, area.region, part.gray, styled = true, color = part.color, kind = kind, infoBox = true),
                reading, area.region, part.gray, part.color, modes = true, kind = kind, screen = image.gray, screenColor = image.color,
                beside = false, fixed = true)
            val texts = shown.getJSONArray("texts").strings()
            assertEquals(name, texts, made.paragraphs)
            assertEquals(name, 1, made.blocks?.size)
            val block = made.blocks!!.single()
            assertEquals(name, shown.getInt("rows"), block.rows)
            val paint = block.paint
            assertNotNull(name, paint)
            assertEquals(name, TextPaint.MODE_COVER, paint!!.mode)
            assertTrue(name, paint.cover.left >= area.region.left - 0.002 && paint.cover.top >= area.region.top - 0.002 &&
                paint.cover.right <= area.region.right + 0.002 && paint.cover.bottom <= area.region.bottom + 0.002)
            assertEquals(name, texts.sumOf { text -> text.count { it == ButtonIcons.MARKER } }, made.icons?.sumOf { it.size } ?: 0)
        }
    }

    /**
     * Uçtan uca: hazır alanlar, kutu ve dükkânın otomatik alanları birlikte önerilince yalnız kutu, tek seferde çevrilir;
     * yardım türü kapalıyken hiçbir şey çevrilmez.
     */
    @Test
    fun watcherTranslatesOnlyTheBox() {
        for (shown in frames) for (help in listOf(true, false)) {
            val name = shown.getString("frame")
            val image = load(name)
            val areas = recorded(name)
            val readings = areas.associate { (area, reading) -> area.id to reading }
            val sent = mutableListOf<Pair<String, String>>()
            val calls = mutableListOf<String>()
            val sender = object : RegionSender {
                override fun sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?) = sendRegion(id, text, box, lineHeight, null, null)
                override fun sendRegion(
                    id: String, text: String, box: TextBox?, lineHeight: Double?, icons: List<IconPlacement>?, blocks: List<ScreenTranslation.Item>?,
                ) {
                    if (text.isNotEmpty()) sent += id to text
                }
                override fun clearRegions() = Unit
            }
            val translator = object : TextTranslator {
                override fun translate(text: String): String {
                    synchronized(calls) { calls += text }
                    return "Türkçesi burada."
                }
            }
            var time = 0L
            val watcher = RegionWatcher({ readings[it.pixels as String] ?: Reading.Empty }, translator, sender, clock = { time })
            watcher.allows = { it != ScreenTextKind.HELP || help }
            watcher.onPage = { true }
            val whole = crop(image, CropRegion(0.0, 1.0, 0.0, 1.0))
            val offered = (areas.map { it.first } + GameAreaPresets.areas("GTA 6")).map { area ->
                val part = crop(image, area.region)
                area to RegionWatcher.Crop(area.id, ByteArray(RegionSignature.WIDTH * RegionSignature.HEIGHT) { 1 }, part.gray, part.color,
                    screen = whole.gray, screenColor = whole.color)
            }
            repeat(4) {
                watcher.pass(offered.map { it.first.id }.toSet(), offered)
                time += RegionWatcher.AUTO_INTERVAL_MS
            }
            assertEquals("$name $help", if (help) listOf(InfoBox.AREA_ID) else emptyList<String>(), sent.map { it.first })
            assertEquals("$name $help: $calls", if (help) 1 else 0, calls.size)
        }
    }

    /**
     * Kitap sayfası kuralları ([PrintedPage], #1385) kutuya dokunmaz: dükkânda basılı sayfa bulunmaz; bulunsa da kutunun açık
     * yazısı sayfanın koyu yazısı sayılıp atılmaz.
     */
    @Test
    fun printedPageRulesKeepTheBox() {
        for (shown in frames) {
            val name = shown.getString("frame")
            val image = load(name)
            val (area, reading) = recorded(name).first { InfoBox.isBox(it.first.id) }
            var time = 1_000L
            val detector = ScreenTextDetector { time }
            repeat(12) {
                detector.update(detector.sample(image.width, image.height, image.limited), emptyList())
                assertFalse(name, detector.onPage(area.region.box))
                time += 100
            }
            val dropped = PrintedPage.split(reading, area.region.box, { true }, InkTone.pageSampler(crop(image, area.region).gray)).second
            assertEquals(name, emptyList<String>(), dropped.map { it.text })
        }
    }

    /** Kutu ekrandayken öteki otomatik alanlardan ne kutunun satırları ne de dükkânın tabelaları çevrilir. */
    @Test
    fun signsAndRepeatedLinesAreNotTranslated() {
        for (shown in frames) {
            val name = shown.getString("frame")
            for ((area, reading) in recorded(name).filter { !InfoBox.isBox(it.first.id) }) {
                assertEquals("$name ${area.id}", emptyList<String>(),
                    InfoBox.outside(reading, area.region, region(shown.getJSONArray("box"))).lines.map { it.text })
                assertEquals(reading.lines.size, InfoBox.outside(reading, area.region, null).lines.size)
            }
        }
        val outside = fixture.getJSONObject("outside")
        for (line in outside.getJSONArray("lines").objects()) {
            val x = line.getDouble("x")
            val y = line.getDouble("y")
            val reading = Reading(listOf(TextLine(line.getString("text"), TextBox(x - 0.03, y - 0.01, x + 0.03, y + 0.01))))
            val kept = InfoBox.outside(reading, CropRegion(0.0, 1.0, 0.0, 1.0), region(outside.getJSONArray("box"))).lines.isNotEmpty()
            assertEquals(line.getString("text"), line.getBoolean("kept"), kept)
        }
    }

    /** Kutu varken onunla kesişen hazır yardım alanı okunmaz, mesaj alanı okunur; kutu kullanıcının alanı sayılmaz. */
    @Test
    fun helpPresetYieldsToTheBox() {
        val box = ExtraArea(InfoBox.AREA_ID, InfoBox.AREA_NAME, region(fixture.getJSONObject("outside").getJSONArray("box")))
        val presets = GameAreaPresets.areas("GTA 6")
        assertEquals(listOf(InfoBox.AREA_ID, GameAreaPresets.PHONE_ID), RegionWatcher.yieldingPresets(listOf(box) + presets).map { it.id })
        assertEquals(presets.map { it.id }, RegionWatcher.yieldingPresets(presets).map { it.id })
        assertFalse(RegionWatcher.isOwnArea(box))
    }

    /**
     * Bulucu: kutu iki örnekte önerilir; dükkânın tabelaları menü sayılmaz, açık menü kutu belirince kapanır; kutu kalkınca
     * alan da kalkar.
     */
    @Test
    fun detectorOffersTheBoxAndClosesTheMenu() {
        val menu = load("gta6-menu-gorevler")
        for (shown in frames) {
            val name = shown.getString("frame")
            val image = load(name)
            val lines = mutableListOf<String>()
            var time = 1_000L
            val detector = ScreenTextDetector { time }
            detector.onLog = { lines += it }
            var areas = emptyList<ExtraArea>()
            fun sample(picture: Picture, count: Int) = repeat(count) {
                areas = detector.update(detector.sample(picture.width, picture.height, picture.limited), emptyList(), subtitle = CropRegion())
                time += 100
            }
            sample(menu, 12)
            assertTrue(areas.any { it.menu })
            sample(image, 2)
            assertEquals(name, InfoBox.AREA_ID, areas.firstOrNull()?.id)
            assertTrue(name, areas.none { it.menu })
            sample(image, 20)
            assertEquals(name, 1, areas.count { InfoBox.isBox(it.id) })
            assertTrue(name, areas.none { it.menu })
            sample(menu, 9)
            assertTrue(name, areas.none { InfoBox.isBox(it.id) })
            assertEquals("$lines", 2, lines.count { it.startsWith("bilgi kutusu") })
            // Kutu ekrandayken açılan gerçek menü yine menüdür.
            sample(menu, 12)
            assertTrue(name, areas.any { it.menu })
        }
        // Kutunun yeri kullanıcının kendi ek alanının içindeyse kendi alanı olmaz.
        val image = load("gta6-1897-ipucu-garaj")
        var time = 1_000L
        val detector = ScreenTextDetector { time }
        repeat(6) {
            val areas = detector.update(detector.sample(image.width, image.height, image.limited), listOf(CropRegion(0.2, 0.5, 0.0, 0.3)))
            assertTrue(areas.none { InfoBox.isBox(it.id) })
            time += 100
        }
    }

    @Test
    fun track() {
        for (item in fixture.getJSONArray("track").objects()) {
            val track = InfoBox.Track()
            val steps = item.getJSONArray("steps")
            val open = item.getJSONArray("open")
            for (i in 0 until steps.length()) {
                val step = steps.getJSONArray(i)
                val found = if (step.isNull(1)) null else TextBox(0.0167, 0.2667, step.getDouble(1), step.getDouble(2))
                val right = track.next(found, step.getLong(0))?.right
                assertEquals("${item.getString("note")} $step", if (open.isNull(i)) null else open.getDouble(i), right)
            }
        }
    }

    @Test
    fun glyphsAndParagraphs() {
        val glyphs = fixture.getJSONObject("glyphs")
        for (text in glyphs.getJSONArray("yes").strings()) assertTrue(text, InfoBox.isGlyph(text))
        for (text in glyphs.getJSONArray("no").strings()) assertFalse(text, InfoBox.isGlyph(text))
        for (item in fixture.getJSONArray("paragraphs").objects()) {
            val lines = item.getJSONArray("lines").strings().map { text ->
                TextLine(text, icons = List(text.count { it == ButtonIcons.MARKER }) { IconSlot(TextBox(0.0, 0.0, 0.1, 0.1), "") })
            }
            val (texts, icons) = InfoBox.paragraphs(lines)
            assertEquals(item.getJSONArray("texts").strings(), texts)
            assertEquals(texts.map { text -> text.count { it == ButtonIcons.MARKER } }, icons.map { it.size })
        }
    }
}
