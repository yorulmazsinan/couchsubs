// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.io.File
import kotlin.math.ceil
import kotlin.math.floor
import kotlin.math.roundToInt
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Kendi ek alanın kenarını aşan yazı bütün olarak bir kez okunur ([OwnAreas]; CS-HHF85X, CS-226Y95). Ortak deneme dosyası
 * own-areas.json (core/Tests/CouchSubsCoreTests/Fixtures'taki ile aynı); gerçek kareler testdata/frames, okumaları
 * testdata/frames/ocr/screen. Mac/iPhone (OwnAreaTests.swift) ve Windows (OwnAreaTests.cs) aynı dosyaları okur.
 */
class OwnAreaTest {
    private val directory: File = generateSequence(File(System.getProperty("user.dir")!!).absoluteFile) { it.parentFile }
        .map { File(it, "testdata/frames") }
        .first { File(it, "frames.json").isFile }

    private val fixture = JSONObject(javaClass.getResource("/fixtures/own-areas.json")!!.readText())

    private fun JSONArray.objects() = (0 until length()).map { getJSONObject(it) }
    private fun JSONArray.arrays() = (0 until length()).map { getJSONArray(it) }
    private fun JSONArray.ints() = (0 until length()).map { getInt(it) }
    private fun JSONArray.strings() = (0 until length()).map { getString(it) }
    private fun box(v: JSONArray) = TextBox(v.getDouble(0), v.getDouble(1), v.getDouble(2), v.getDouble(3))
    private fun region(v: JSONArray) = CropRegion(v.getDouble(1), v.getDouble(3), v.getDouble(0), v.getDouble(2))

    @Test
    fun sharedFixtureIsTheSame() {
        val shared = File(directory, "../../core/Tests/CouchSubsCoreTests/Fixtures/own-areas.json")
        assertEquals(shared.readText(), javaClass.getResource("/fixtures/own-areas.json")!!.readText())
    }

    @Test
    fun split() {
        for (item in fixture.getJSONArray("splits").objects()) {
            val parts = OwnAreas.split(item.getJSONArray("lines").arrays().map { if (it.length() == 0) null else box(it) },
                item.getJSONArray("owns").arrays().map(::region), item.optJSONArray("clipped")?.ints().orEmpty().toSet(),
                item.optBoolean("held"))
            assertEquals(item.getString("name"), item.getJSONArray("cut").ints(), parts.cut)
            assertEquals(item.getString("name"), item.getJSONArray("inside").ints(), parts.inside)
        }
    }

    @Test
    fun life() {
        for (life in fixture.getJSONArray("lives").objects()) {
            val yields = OwnAreaYield()
            for (step in life.getJSONArray("steps").objects()) {
                val at = step.getLong("at")
                if (!step.has("gone")) {
                    step.optJSONArray("read")?.let { read -> yields.read("auto-1", read.arrays().map(::box), at) }
                    if (step.has("reject")) yields.reject("auto-1", at)
                    yields.offered("auto-1", step.optJSONArray("rendered")?.arrays().orEmpty().map(::box), at)
                }
                yields.expire(at)
                val taken = yields.taken(region(life.getJSONArray("own")), at)
                val name = "${life.getString("name")} $at"
                assertEquals(name, step.getInt("drawn"), taken.drawn.size)
                assertEquals(name, step.getInt("waiting"), taken.waiting.size)
            }
        }
    }

    @Test
    fun summary() {
        for (item in fixture.getJSONArray("summaries").objects()) {
            val areas = item.getJSONArray("areas").objects().map { ExtraArea(it.getString("id"), it.getString("name"), region(it.getJSONArray("region"))) }
            assertEquals(if (item.isNull("line")) null else item.getString("line"), OwnAreas.summary(areas))
        }
    }

    // Gerçek kare: dedektör ve izleyici birlikte

    private class Picture(val gray: GrayFrame, val rgb: IntArray, val width: Int, val height: Int) {
        val color = { x: Int, y: Int -> rgb[y * width + x] }
        /** Çözücünün sınırlı aralık (16-235) Y düzlemi. */
        val limited = { x: Int, y: Int -> 16 + gray.at(x, y) * 219 / 255 }
    }

    private fun picture(rgb: IntArray, width: Int, height: Int): Picture {
        val luma = ByteArray(rgb.size) { i ->
            val c = rgb[i]
            ((299 * ((c shr 16) and 0xff) + 587 * ((c shr 8) and 0xff) + 114 * (c and 0xff)) / 1000).toByte()
        }
        return Picture(GrayFrame(luma, width, height), rgb, width, height)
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

    private fun crop(source: Picture, region: CropRegion): RegionWatcher.Crop {
        val x0 = floor(source.width * region.left).toInt().coerceIn(0, source.width)
        val x1 = ceil(source.width * region.right).toInt().coerceIn(0, source.width)
        val y0 = floor(source.height * region.top).toInt().coerceIn(0, source.height)
        val y1 = ceil(source.height * region.bottom).toInt().coerceIn(0, source.height)
        val width = x1 - x0
        val cut = picture(IntArray(width * (y1 - y0)) { i -> source.rgb[(y0 + i / width) * source.width + x0 + i % width] }, width, y1 - y0)
        val signature = RegionSignature.of(ByteArray(cut.rgb.size) { i -> cut.gray.at(i % width, i / width).toByte() }, width, y1 - y0)
        return RegionWatcher.Crop(region, signature, cut.gray, cut.color, source.gray, source.color)
    }

    private fun lines(name: String): List<TextLine> =
        JSONObject(File(directory, "ocr/screen/$name.json").readText()).getJSONArray("lines").objects().filter { it.has("box") }.map { line ->
            TextLine(line.getString("text"), box(line.getJSONArray("box")),
                confidence = if (line.has("confidence")) line.getDouble("confidence").toFloat() else null)
        }

    /**
     * Karenin kayıtlı okuması; alanın kenarında kalan satır gerçek okumadaki gibi kesilir (yatayda sığan harfleri kalır,
     * dikeyde yarısından azı görünen satır okunmaz).
     */
    private fun read(lines: List<TextLine>, r: CropRegion): Reading {
        val width = r.right - r.left
        val height = r.bottom - r.top
        return Reading(lines.mapNotNull { line ->
            val b = line.box!!
            val left = maxOf(b.left, r.left)
            val right = minOf(b.right, r.right)
            val top = maxOf(b.top, r.top)
            val bottom = minOf(b.bottom, r.bottom)
            if (right <= left || bottom - top < 0.5 * (b.bottom - b.top)) return@mapNotNull null
            val from = (line.text.length * (left - b.left) / (b.right - b.left)).roundToInt()
            val to = (line.text.length * (right - b.left) / (b.right - b.left)).roundToInt()
            val text = line.text.substring(from, to).trim()
            if (text.isEmpty()) null
            else TextLine(text, TextBox((left - r.left) / width, (top - r.top) / height, (right - r.left) / width, (bottom - r.top) / height),
                confidence = line.confidence)
        })
    }

    /** Çeviri yerine sıra numarası döner ("satır 3"); kutunun kaynağı [source]'tan okunur. */
    private class Translator(private val fails: String? = null) : TextTranslator {
        private val sources = mutableListOf<String>()

        override fun translate(text: String): String {
            if (fails != null && text.startsWith(fails)) throw IllegalStateException("çevrilemedi")
            sources.add(text)
            return "satır ${sources.size - 1}"
        }

        fun source(item: ScreenTranslation.Item): String {
            val words = item.translation.split(Regex("\\s+"))
            val found = words.indices.filter { words[it] == "satır" || words[it] == "SATIR" }.map { sources[words[it + 1].toInt()] }
            return if (found.isEmpty()) item.translation else found.joinToString(" ")
        }
    }

    private class Server : RegionSender {
        /** Alanların ekrandaki kutuları. */
        val shown = sortedMapOf<String, List<ScreenTranslation.Item>>()
        override fun sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?) = sendRegion(id, text, box, lineHeight, null, null)
        override fun sendRegion(
            id: String, text: String, box: TextBox?, lineHeight: Double?, icons: List<IconPlacement>?, blocks: List<ScreenTranslation.Item>?,
        ) {
            if (text.isEmpty() || blocks == null) shown.remove(id) else shown[id] = blocks
        }
        override fun clearRegions() = shown.clear()
    }

    private class Outcome(val texts: Map<String, List<String>>, val overlaps: Boolean, val log: List<String>)

    /**
     * Kare 60 kez (100 ms arayla) gelir; izleyici her 500 ms'de bir tur atar. [wired] false: eski davranış; kendi alan
     * dedektörde yalnız dışlanır ve otomatik alanlarla birbirinden habersiz okunur (iki ayrı izleyici).
     */
    private fun run(name: String, own: CropRegion, wired: Boolean = true, allows: ((ScreenTextKind) -> Boolean)? = null): Outcome {
        val image = load(name)
        val lines = lines(name)
        val detector = ScreenTextDetector()
        val server = Server()
        val translator = Translator()
        var time = 0L
        val log = mutableListOf<String>()
        val watchers = List(if (wired) 1 else 2) {
            RegionWatcher({ read(lines, it.pixels as CropRegion) }, translator, server, clock = { time }).also { watcher ->
                watcher.translatesUiCommands = true
                if (allows != null) watcher.allows = allows
                watcher.onAutoRejected = { id, readAt -> detector.rejected(id, readAt) }
                watcher.onLog = { log.add(it) }
            }
        }
        val subtitle = CropRegion(top = 0.72, bottom = 0.97, left = 0.14, right = 0.86)
        val mine = listOf(ExtraArea("own", "Bildirim", own))
        val crops = HashMap<CropRegion, RegionWatcher.Crop>()
        fun pass(watcher: RegionWatcher, areas: List<ExtraArea>) =
            watcher.pass(areas.map { it.id }.toSet(), areas.map { it to crops.getOrPut(it.region) { crop(image, it.region) } })
        for (step in 0 until 60) {
            time = step * 100L
            val found = detector.update(detector.sample(image.width, image.height, image.limited), if (wired) emptyList() else listOf(own), time,
                subtitle, if (wired) listOf(own) else emptyList())
            if (step % 5 != 0) continue
            if (wired) pass(watchers[0], mine + found)
            else {
                pass(watchers[0], mine)
                pass(watchers[1], found)
            }
        }
        val others = server.shown.filterKeys { it != "own" }.values.flatten().map { it.box }
        return Outcome(server.shown.mapValues { (_, items) -> items.map(translator::source) },
            server.shown["own"].orEmpty().any { OwnAreas.covers(others, it.box) }, log)
    }

    /**
     * Kartı kesen kendi alanla yazı bütün ve bir kez çizilir; yazı alanın tamamen içindeyse yalnız kendi alan okur. Eski
     * davranışla ([run], wired = false) aynı karelerde yazı kesiliyor ya da iki kutu üst üste çiziliyordu.
     */
    @Test
    fun realFrames() {
        for (item in fixture.getJSONArray("frames").objects()) {
            val frame = item.getString("frame")
            val name = "$frame: ${item.getString("name")}"
            val own = region(item.getJSONArray("own"))
            val whole = item.getJSONArray("whole").strings()
            val now = run(frame, own)
            assertFalse("$name ${now.texts}", now.overlaps)
            val others = now.texts.filterKeys { it != "own" }.values.flatten()
            for (text in whole) assertEquals("$name ${now.texts}", 1, others.count { it == text })
            for (text in item.getJSONArray("ownKeeps").strings()) {
                assertEquals("$name ${now.texts}", 1, now.texts["own"].orEmpty().count { it == text })
                assertFalse(name, text in others)
            }
            for (text in item.optJSONArray("others")?.strings().orEmpty()) assertTrue("$name ${now.texts}", text in others)
            assertEquals("$name ${now.log}", if (whole.isEmpty()) 0 else 1, now.log.count { it == OwnAreas.yieldLine("Bildirim") })
            assertFalse(name, OwnAreas.backLine("Bildirim") in now.log)
            if (whole.isEmpty()) continue
            val before = run(frame, own, wired = false)
            val cut = whole.any { text -> before.texts.none { (id, texts) -> id != "own" && text in texts } }
            assertTrue("eski davranış: yazı kesik ya da iki kutu $name ${before.texts}", cut || before.overlaps)
        }
    }

    /** Ayarlar'da kapalı tür: otomatik alan yazıyı çizmez, kendi alan eskisi gibi okur. */
    @Test
    fun closedKindsLeaveTheOwnAreaAlone() {
        val own = CropRegion(top = 0.44, bottom = 0.70, left = 0.65, right = 0.90)
        val closed = run("gta6-1717-kart-casa", own, allows = { it == ScreenTextKind.PHONE })
        val before = run("gta6-1717-kart-casa", own, wired = false, allows = { it == ScreenTextKind.PHONE })
        assertEquals(before.texts, closed.texts)
        assertEquals(2, closed.texts["own"]?.size)
        assertFalse(OwnAreas.yieldLine("Bildirim") in closed.log)
    }

    // İzleyici tek başına

    /** Bir kare, kendi alan ve yazıyı bütün okuyan otomatik alan. */
    private class Scene(
        val frame: String = "gta6-1717-kart-casa",
        val own: CropRegion = CropRegion(top = 0.44, bottom = 0.70, left = 0.65, right = 0.90),
        val auto: CropRegion = CropRegion(top = 0.306, bottom = 0.639, left = 0.5, right = 0.8125),
        val menu: Boolean = false,
        val allows: (ScreenTextKind) -> Boolean = { true },
    )

    /**
     * Casa kartı ([scene] verilmezse), kartın sağ yarısında kendi alan; [offered]: otomatik alan bu turda önerildi mi (500
     * ms'de bir tur). Her turun sonunda kendi alanın çizili yazıları döner.
     */
    private fun passes(
        count: Int, fails: String? = null, whole: String = "auto-1", scene: Scene = Scene(), offered: (Int) -> Boolean,
    ): Triple<Server, List<String>, List<List<String>>> {
        val image = load(scene.frame)
        val lines = lines(scene.frame)
        val translator = Translator(fails)
        val server = Server()
        val own = ExtraArea("own", "Bildirim", scene.own)
        val auto = ExtraArea(whole, "Screen text", scene.auto, auto = true, menu = scene.menu)
        val crops = listOf(own, auto).associateWith { crop(image, it.region) }
        var time = 0L
        val log = mutableListOf<String>()
        val watcher = RegionWatcher({ read(lines, it.pixels as CropRegion) }, translator, server, clock = { time })
        watcher.translatesUiCommands = scene.menu
        watcher.allows = scene.allows
        watcher.onLog = { log.add(it) }
        val shown = (0 until count).map { turn ->
            time = turn * 500L
            val areas = if (offered(turn)) listOf(own, auto) else listOf(own)
            watcher.pass(areas.map { it.id }.toSet(), areas.map { it to crops[it]!! })
            server.shown["own"].orEmpty().map(translator::source)
        }
        return Triple(server, log, shown)
    }

    /** Bütün yazıyı okuyan alan kalkınca kendi alan 1 sn sonra yeniden okur; arada gidip gelmez. */
    @Test
    fun ownAreaReadsAgainOnceTheWholeTextIsGone() {
        val (server, log, own) = passes(12) { it < 5 }
        assertTrue("$own", own.take(7).all { it.isEmpty() })
        assertTrue("$own", "a buffalo skull chain a safe here." in own[11])
        assertFalse("auto-1" in server.shown)
        assertEquals(1, log.count { it == OwnAreas.yieldLine("Bildirim") })
        assertEquals(1, log.count { it == OwnAreas.backLine("Bildirim") })
    }

    /** Görev satırının alanı ([MissionLine.AREA_ID], #1978) kendi alanın kenarını aşsa da kendi alan yol vermez, okumayı sürdürür. */
    @Test
    fun ownAreaDoesNotYieldToTheMissionLine() {
        val (_, log, own) = passes(8, whole = MissionLine.AREA_ID) { true }
        val alone = passes(8) { false }.third
        assertTrue(alone[7].isNotEmpty())
        assertEquals(alone, own)
        assertFalse("$log", OwnAreas.yieldLine("Bildirim") in log)
    }

    /**
     * Haritanın tuş çubuğunu ortadan kesen kendi alan, bulucu menü durumunda (CS-M56QGJ): otomatik alan çubuğu bütün çizdiği
     * sürece kendi alan yol verir. Türü seçen ayar iki yolda aynı olmalı: menüler kapalıyken çubuk yardım, açıkken menüdür.
     * İkisi de kapalıysa otomatik alan çizmez, kendi alan okumayı sürdürür.
     */
    @Test
    fun ownAreaYieldsToTheMapButtonBarInMenuState() {
        for ((menus, help) in listOf(false to true, true to false, false to false)) {
            val scene = Scene("gta6-harita-kart", CropRegion(top = 0.70, bottom = 0.97, left = 0.80, right = 0.90),
                CropRegion(top = 0.68, bottom = 0.98, left = 0.82, right = 0.99), menu = true) { kind ->
                when (kind) {
                    ScreenTextKind.MENU -> menus
                    ScreenTextKind.HELP -> help
                    else -> kind != ScreenTextKind.OTHER
                }
            }
            val (server, log, own) = passes(8, scene = scene) { true }
            val drawn = menus || help
            assertEquals("menüler $menus $log", drawn, "auto-1" in server.shown)
            assertEquals("menüler $menus: $own", drawn, own[7].isEmpty())
            assertEquals("menüler $menus $log", if (drawn) 1 else 0, log.count { it == OwnAreas.yieldLine("Bildirim") })
        }
    }

    /** Bütün yazı sonradan bulunuyor: kesik kutu bütün yazı çizilene dek yerinde kalır, çizilince aynı turda kalkar. */
    @Test
    fun theCutBoxGivesWayWhenTheWholeTextIsDrawn() {
        val (server, _, own) = passes(8) { it >= 3 }
        assertTrue("$own", own[3].isNotEmpty())
        assertTrue("$own", own[4].isEmpty() && own[7].isEmpty())
        assertTrue("auto-1" in server.shown)
    }

    /** Bütün yazı okundu ama çevrilemedi: kendi alan 2 sn'den çok beklemez (yazıyı kimsenin okumadığı durum olmaz). */
    @Test
    fun ownAreaDoesNotWaitForATextThatIsNeverDrawn() {
        val (_, _, own) = passes(12, fails = "Yasmani") { true }
        assertTrue("$own", own[1].isEmpty())
        assertTrue("$own", "a buffalo skull chain a safe here." in own[11])
    }
}
