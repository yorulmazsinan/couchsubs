// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import java.io.File
import kotlin.math.ceil
import kotlin.math.floor
import kotlin.math.roundToInt
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Harita ekranda durdukça açık sayılır, sonradan açılan görev kartı bütün çevrilir; harita kapanınca altyazı hemen döner
 * ([MapWatch], [ScreenTextDetector.noteMap], [ScreenLock.appeared]; CS-37EEVX, CS-M56QGJ). Ortak deneme dosyası map-watch.json
 * (core/Tests/CouchSubsCoreTests/Fixtures'taki ile aynı); gerçek kareler testdata/frames, okumaları testdata/frames/ocr/screen.
 * Mac/iPhone (MapWatchTests.swift) ve Windows (MapWatchTests.cs) aynı dosyaları okur.
 */
class MapWatchTest {
    private val directory: File = generateSequence(File(System.getProperty("user.dir")!!).absoluteFile) { it.parentFile }
        .map { File(it, "testdata/frames") }
        .first { File(it, "frames.json").isFile }

    private val fixture = JSONObject(javaClass.getResource("/fixtures/map-watch.json")!!.readText())

    private fun JSONArray.objects() = (0 until length()).map { getJSONObject(it) }
    private fun JSONArray.numbers() = (0 until length()).map { getDouble(it) }
    private fun JSONArray.strings() = (0 until length()).map { getString(it) }
    private fun box(v: JSONArray) = TextBox(v.getDouble(0), v.getDouble(1), v.getDouble(2), v.getDouble(3))

    @Test
    fun sharedFixtureIsTheSame() {
        val shared = File(directory, "../../core/Tests/CouchSubsCoreTests/Fixtures/map-watch.json")
        assertEquals(shared.readText(), javaClass.getResource("/fixtures/map-watch.json")!!.readText())
    }

    @Test
    fun lives() {
        for (life in fixture.getJSONArray("lives").objects()) {
            val watch = MapWatch()
            for (step in life.getJSONArray("steps").objects()) {
                val at = step.getLong("at")
                val name = "${life.getString("name")} $at"
                fun names(key: String) = step.optJSONArray(key)?.strings().orEmpty()
                watch.keep(names("ids").toSet(), names("offered").toSet())
                names("read").forEach { watch.read(it, at) }
                names("lose").forEach { watch.lose(it) }
                names("release").forEach { watch.release(it) }
                assertEquals(name, if (step.isNull("settle")) null else step.getBoolean("settle"), watch.settle(at))
                assertEquals(name, step.getBoolean("shown"), watch.shown(at))
            }
        }
    }

    /** Kilitli düzende boş yerde beliren uzun paragraf ekranı değiştirir ([ScreenLock.appeared]). */
    @Test
    fun appearedParagraph() {
        fun blocks(list: JSONArray) = list.objects().map { ScreenLock.Block(it.getString("key"), box(it.getJSONArray("box"))) }
        for (item in fixture.getJSONArray("appeared").objects()) {
            assertEquals(item.getString("name"), item.getBoolean("expected"),
                ScreenLock.appeared(blocks(item.getJSONArray("old")), blocks(item.getJSONArray("new"))))
        }
    }

    /**
     * Panelin kenarını aşan yazının alanı kenarda kesilmez ([ScreenTextDetector.clipped], CS-4RTRJH); listenin alanı kesilir.
     */
    @Test
    fun panelEdge() {
        fun tiles(runs: JSONArray) = (0 until runs.length()).map { runs.getJSONArray(it) }.flatMap { run ->
            (run.getInt(1)..run.getInt(2)).map { run.getInt(0) * ScreenTextDetector.COLUMNS + it }
        }
        for (item in fixture.getJSONArray("edges").objects()) {
            val bright = tiles(item.getJSONArray("bright")).toSet()
            val region = ScreenTextDetector.clipped(CropRegion(top = 0.2, bottom = 0.8, left = 0.1, right = 0.9), tiles(item.getJSONArray("tiles")),
                ScreenTextDetector.MapPanel(item.getBoolean("left"), item.getInt("width"))) { it !in bright }
            val sides = item.getJSONArray("expected").numbers()
            assertEquals(item.getString("name"), CropRegion(top = 0.2, bottom = 0.8, left = sides[0], right = sides[1]), region)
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

    /**
     * Kare: siyahı [black] kadar yükseltilmiş (yakalama programı) ve [patch] verilirse kartın yerine haritanın başka karoları.
     * [sea]: sağdaki koyu deniz.
     */
    private fun picture(image: Picture, black: Int, patch: JSONObject? = null, sea: JSONObject? = null): Picture {
        val rgb = image.rgb.copyOf()
        if (patch != null) {
            val to = patch.getJSONArray("to").numbers()
            val from = patch.getJSONArray("from").numbers()
            val w = image.width.toDouble() / ScreenTextDetector.COLUMNS
            val h = image.height.toDouble() / ScreenTextDetector.ROWS
            val width = ((to[2] - to[0]) * w).toInt()
            for (y in 0 until ((to[3] - to[1]) * h).toInt()) {
                System.arraycopy(image.rgb, ((from[1] * h).toInt() + y) * image.width + (from[0] * w).toInt(), rgb,
                    ((to[1] * h).toInt() + y) * image.width + (to[0] * w).toInt(), width)
            }
        }
        if (sea != null) sea(rgb, image.width, image.height, sea, card = patch == null)
        if (black > 0) for (i in rgb.indices) {
            fun lift(shift: Int) = (black + ((rgb[i] shr shift) and 0xff) * (255 - black) / 255) shl shift
            rgb[i] = lift(16) or lift(8) or lift(0)
        }
        return picture(rgb, image.width, image.height)
    }

    /**
     * column karosundan sağı GTA 6 haritasının koyu denizi olur (CS-4RTRJH): keep dikdörtgenlerinin (ilki görev kartı) açık
     * yazısı kalır, kartın zemini biraz daha açıktır; kart yokken ([card] false) yeri de denizdir.
     */
    private fun sea(rgb: IntArray, width: Int, height: Int, sea: JSONObject, card: Boolean) {
        val keep = sea.getJSONArray("keep").let { list -> (0 until list.length()).map { list.getJSONArray(it).numbers() } }
        for (y in height * 88 / 1000 until height) for (x in sea.getInt("column") * width / ScreenTextDetector.COLUMNS until width) {
            val fx = (x + 0.5) / width
            val fy = (y + 0.5) / height
            val inside = keep.indexOfFirst { fx > it[0] && fx < it[2] && fy > it[1] && fy < it[3] }
            val c = rgb[y * width + x]
            val luma = (299 * ((c shr 16) and 0xff) + 587 * ((c shr 8) and 0xff) + 114 * (c and 0xff)) / 1000
            if (if (inside == 0) card && luma >= 120 else inside > 0 && luma >= 150) continue
            rgb[y * width + x] = if (inside == 0 && card) 0x1E202A else 0x161A38
        }
    }

    /** Kartsız ([from]) ile kartlı kare arası: kart belirirken, yüzde [share]. */
    private fun blend(from: Picture, to: Picture, share: Int): Picture = picture(IntArray(from.rgb.size) { i ->
        fun mix(shift: Int) = ((((from.rgb[i] shr shift) and 0xff) * (100 - share) + ((to.rgb[i] shr shift) and 0xff) * share) / 100) shl shift
        mix(16) or mix(8) or mix(0)
    }, from.width, from.height)

    private fun lines(name: String): List<TextLine> =
        JSONObject(File(directory, "ocr/screen/$name.json").readText()).getJSONArray("lines").objects().filter { it.has("box") }.map { line ->
            TextLine(line.getString("text"), box(line.getJSONArray("box")),
                confidence = if (line.has("confidence")) line.getDouble("confidence").toFloat() else null)
        }

    /**
     * Karenin kayıtlı okuması; alanın kenarında kalan satır gerçek okumadaki gibi kesilir.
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

    /** Kartın belirme adımları (fade: yüzde; her biri fadeMs). */
    private fun fade(scene: JSONObject): List<Int> = scene.optJSONArray("fade")?.numbers()?.map { it.toInt() } ?: emptyList()

    /** Çeviri yerine sıra numarası döner ("satır 3"); kutunun kaynağı [source]'tan okunur. */
    private class Translator : TextTranslator {
        private val sources = mutableListOf<String>()

        override fun translate(text: String): String {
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

    /**
     * Haritanın açılışından sonra (ms) menü durumunun ([menu]) ve altyazı bekletmesinin ([held]) değiştiği anlar, kart açıkken
     * ([texts]) ve harita kapandıktan sonra ([left]) çizili yazılar, "harita kapandı" satırları ([closed]).
     */
    private class Outcome(
        val menu: List<Pair<Long, Boolean>>, val held: List<Pair<Long, Boolean>>, val texts: List<String>, val left: List<String>, val closed: Int,
    )

    /**
     * Karanlık oyun (1 sn), kartsız harita, (varsa) kartın belirişi, kartlı harita, yeniden oyun (3 sn). Örnek 100 ms'de bir, tur
     * 500 ms'de (passMs) bir. [menus] false: Ayarlar'da "Görev ve İpuçları" seçili.
     */
    private fun run(scene: JSONObject, menus: Boolean): Outcome {
        val image = load(scene.getString("frame"))
        val lines = lines(scene.getString("frame"))
        val patch = scene.getJSONObject("patch")
        val to = patch.getJSONArray("to").numbers()
        val bare = lines.filterNot { line ->
            val box = line.box!!
            val x = (box.left + box.right) / 2 * ScreenTextDetector.COLUMNS
            val y = (box.top + box.bottom) / 2 * ScreenTextDetector.ROWS
            x > to[0] && x < to[2] && y > to[1] && y < to[3]
        }
        val black = scene.getInt("black")
        val game = picture(IntArray(image.rgb.size) { 0x0C0C0C }, image.width, image.height)
        val sea = scene.optJSONObject("sea")
        val passMs = scene.optLong("passMs", 500)
        val map = picture(image, black, patch, sea)
        val card = picture(image, black, null, sea)
        val stages = listOf(Triple(game, emptyList(), 1000), Triple(map, bare, scene.getInt("mapMs"))) +
            fade(scene).map { share -> Triple(blend(map, card, share), if (share > 50) lines else bare, scene.getInt("fadeMs")) } +
            listOf(Triple(card, lines, scene.getInt("cardMs")), Triple(game, emptyList(), 3000))
        val detector = ScreenTextDetector()
        val server = Server()
        val translator = Translator()
        var time = 0L
        var shown = emptyList<TextLine>()
        var closed = 0
        val watcher = RegionWatcher({ read(shown, it.pixels as CropRegion) }, translator, server, clock = { time }).also { watcher ->
            watcher.translatesUiCommands = true
            watcher.allows = { menus || (it != ScreenTextKind.MENU && it != ScreenTextKind.OTHER) }
            watcher.onAutoRejected = { id, readAt -> detector.rejected(id, readAt) }
            watcher.onMap = { detector.noteMap(it, time) }
            watcher.onLog = { if (it == MapWatch.CLOSED_LINE) closed++ }
        }
        val subtitle = CropRegion(top = 0.72, bottom = 0.97, left = 0.14, right = 0.70)
        val own = scene.optJSONArray("own")?.numbers()?.let { CropRegion(top = it[1], bottom = it[3], left = it[0], right = it[2]) }
        val fixed = if (own != null) listOf(ExtraArea("own", "Telefon", own)) else GameAreaPresets.areas("Grand Theft Auto VI")
        val menu = mutableListOf<Pair<Long, Boolean>>()
        val held = mutableListOf<Pair<Long, Boolean>>()
        var texts = emptyList<String>()
        fun drawn() = server.shown.values.flatten().map(translator::source)
        for ((index, stage) in stages.withIndex()) {
            val (frame, read, ms) = stage
            shown = read
            // Siyahı yükseltilmiş kare olduğu gibi verilir (çözücünün 16-235 aralığı siyahı bir kez daha yükseltirdi): dedektörün
            // gördüğü parlaklık Mac ve Windows denemelerindekiyle aynı.
            val sample = detector.sample(frame.width, frame.height, if (black > 0) frame.gray::at else frame.limited)
            val crops = HashMap<CropRegion, RegionWatcher.Crop>()
            repeat(ms / 100) {
                val found = detector.update(sample, emptyList(), time, subtitle, listOfNotNull(own))
                if (time % passMs == 0L) {
                    val areas = fixed + found
                    watcher.pass(areas.map { it.id }.toSet(), areas.map { it to crops.getOrPut(it.region) { crop(frame, it.region) } }, capturedAt = time)
                }
                val holds = detector.menu || watcher.mapRecentlyRead
                if (detector.menu != (menu.lastOrNull()?.second ?: false)) menu.add(time - 1000 to detector.menu)
                if (holds != (held.lastOrNull()?.second ?: false)) held.add(time - 1000 to holds)
                time += 100
            }
            if (index == stages.size - 2) texts = drawn()
        }
        return Outcome(menu, held, texts, drawn(), closed)
    }

    /**
     * Harita açık menüyü sürdürürken okunan konuşma satırı önceliklidir: menü hemen biter (#1240). İzleyici artık bildirmiyorsa
     * (tur dönmüyor) harita [ScreenTextDetector.MAP_NOTE_MS] sonra sayılmaz, menü takılı kalmaz.
     */
    @Test
    fun dialogueAndSilenceEndTheMap() {
        val image = load("gta6-harita-kart")
        for (speaks in listOf(true, false)) {
            val detector = ScreenTextDetector()
            val sample = detector.sample(image.width, image.height, image.limited)
            var time = 0L
            fun play(ms: Long, noted: Boolean) = repeat((ms / 100).toInt()) {
                detector.update(sample, emptyList(), time)
                if (noted) detector.noteMap(true, time)
                time += 100
            }
            play(8000, noted = true)
            assertTrue(detector.menu)
            if (speaks) {
                detector.noteDialogue(time)
                assertEquals(false, detector.menu)
                play(1000, noted = true)
                assertEquals(false, detector.menu)
            } else {
                play(ScreenTextDetector.MAP_NOTE_MS - 500, noted = false)
                assertTrue(detector.menu)
                play(1000, noted = false)
                assertEquals(false, detector.menu)
            }
        }
    }

    /**
     * Yavaş okuma sürerken kart açıldı, sonra eski yazının reddi geldi: alan yine kalkar ama okunan kareden sonra değişen
     * karolar reddedilmez, kart bütün önerilir. Okunan kare kartlıysa (ya da zamanı bilinmiyorsa) ret eskisi gibidir; örnek
     * kareden 40 ms sonra işlenir.
     */
    @Test
    fun lateReject() {
        for (scene in fixture.getJSONArray("lateRejects").objects()) {
            val name = scene.getString("name")
            val image = load(scene.getString("frame"))
            val black = scene.getInt("black")
            val map = picture(image, black, scene.getJSONObject("patch"))
            val card = picture(image, black)
            val noted = scene.getBoolean("noted")
            val lines = scene.getJSONArray("card").let { list -> (0 until list.length()).map { list.getJSONArray(it).numbers() } }
            // Alan kartın satırlarının ne kadarını kaplıyor (0-1).
            fun share(r: CropRegion) = lines.map { b ->
                maxOf(0.0, minOf(b[2], r.right) - maxOf(b[0], r.left)) * maxOf(0.0, minOf(b[3], r.bottom) - maxOf(b[1], r.top)) /
                    ((b[2] - b[0]) * (b[3] - b[1]))
            }.average()
            fun covered(readAt: (Long) -> Long?): Boolean {
                val detector = ScreenTextDetector()
                var time = 0L
                fun play(frame: Picture, ms: Int) {
                    val sample = detector.sample(frame.width, frame.height, if (black > 0) frame.gray::at else frame.limited)
                    repeat(ms / 100) {
                        if (noted && time % 500 == 0L) detector.noteMap(true, time)
                        detector.update(sample, emptyList(), time + 40, CropRegion(top = 0.72, bottom = 0.97, left = 0.14, right = 0.70), frameAt = time)
                        time += 100
                    }
                }
                play(map, scene.getInt("mapMs"))
                val read = time - 100
                val ids = detector.areas.map { it.id }.toSet()
                play(card, scene.getInt("rejectMs"))
                // Harita okunurken önerilmişti, okuma sürerken kart onun yerinde açıldı.
                val old = detector.areas.filter { it.id in ids }.maxBy { share(it.region) }
                assertTrue(name, share(old.region) > 0.5)
                detector.rejected(old.id, readAt(read))
                assertTrue(name, detector.areas.none { it.id == old.id })
                play(card, 3000)
                return detector.areas.any { share(it.region) > 0.95 }
            }
            assertTrue(name, covered { it })
            assertTrue(name, !covered { it + 100 })
            assertTrue(name, !covered { null })
        }
    }

    /**
     * Harita 8 sn hareketsiz durduktan sonra açılan kart bütün ve bir kez çevrilir (menüler kapalıyken de). Altyazı bekletmesi
     * arada gidip gelmez, harita kapanınca en geç bir tur sonra biter; menü durumu açıldıysa harita kapanana dek sürer.
     */
    @Test
    fun realFrames() {
        for (scene in fixture.getJSONArray("scenes").objects()) for (menus in listOf(true, false)) {
            val closes = scene.getLong("mapMs") + fade(scene).size * scene.optLong("fadeMs") + scene.getLong("cardMs")
            val result = run(scene, menus)
            val name = "${scene.getString("frame")} +${scene.getInt("black")} ${scene.getString("name")}, menüler $menus: menü ${result.menu}, " +
                "bekletme ${result.held}, ${result.texts}"
            assertEquals(name, listOf(true, false), result.held.map { it.second })
            assertTrue(name, result.held[0].first <= 1000 && result.held[1].first in closes..closes + 500)
            assertTrue(name, result.menu.isEmpty() || result.menu.map { it.second } == listOf(true, false) && result.menu[1].first >= closes)
            for (text in scene.getJSONArray("card").strings()) assertEquals(name, 1, result.texts.count { it == text })
            assertEquals(name, emptyList<String>(), result.left)
            assertEquals(name, 1, result.closed)
        }
    }
}
