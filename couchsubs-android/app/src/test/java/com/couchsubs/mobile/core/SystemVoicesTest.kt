// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import com.couchsubs.mobile.service.PhoneVoices
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.PI
import kotlin.math.sin
import kotlin.random.Random

/** Seslendirme: telefonun hangi sesi hangi tonla konuşur, sesin cinsiyeti nasıl ölçülür. */
class SystemVoicesTest {
    private fun gender(value: String?) = when (value) {
        "female" -> VoiceGender.FEMALE
        "male" -> VoiceGender.MALE
        else -> null
    }

    // Ortak deneme dosyası fixtures/system-voices.json (Mac SystemVoicesTests.swift ve Windows SystemVoicesTests.cs aynı
    // dosyayı okur).
    @Test
    fun sharedVectors() {
        val cases = JSONObject(Fixtures.text("system-voices.json")).getJSONArray("cases")
        assertTrue(cases.length() > 5)
        for (i in 0 until cases.length()) {
            val item = cases.getJSONObject(i)
            val name = item.getString("name")
            val list = item.getJSONArray("voices")
            val voices = (0 until list.length()).map { list.getJSONObject(it) }.map { voice ->
                SystemVoice(voice.getString("id"), if (voice.isNull("gender")) null else gender(voice.getString("gender")),
                    if (voice.has("hertz")) voice.getDouble("hertz") else null)
            }
            assertEquals(name, if (item.isNull("missing")) null else gender(item.getString("missing")), SystemVoices.missingGender(voices))
            val picks = item.getJSONArray("picks")
            assertEquals(name, DubbingVoice.entries.size, picks.length())
            for (j in 0 until picks.length()) {
                val pick = picks.getJSONObject(j)
                val voice = DubbingVoice.of(pick.getString("voice"))!!
                val expected = SystemVoiceChoice(if (pick.isNull("id")) null else pick.getString("id"),
                    pick.getDouble("pitch").toFloat(), pick.getDouble("rate").toFloat())
                assertEquals("$name: ${voice.id}", expected, SystemVoices.choose(voice, voices))
            }
        }
    }

    /** İnsan sesi gibi: temel frekans ve gittikçe zayıflayan katları. */
    private fun speech(hertz: Double, rate: Int = 24000, seconds: Double = 1.5) = FloatArray((rate * seconds).toInt()) { i ->
        (1..12).sumOf { k -> sin(2 * PI * hertz * k * i / rate) / k }.toFloat() * 0.15f
    }

    private fun wav(samples: FloatArray, rate: Int = 24000) =
        SpeechWav.pcm16(ShortArray(samples.size) { (samples[it] * 32767).toInt().toShort() }, rate)

    @Test
    fun fundamentalFrequencyIsMeasured() {
        for (rate in listOf(8000, 16000, 22050, 24000, 48000)) for (hertz in listOf(85.0, 111.0, 140.0, 210.0, 242.0, 300.0)) {
            val measured = VoicePitch.hertz(speech(hertz, rate), rate)
            assertNotNull("$hertz Hz, $rate", measured)
            assertEquals("$hertz Hz, $rate", hertz, measured!!, hertz * 0.04)
        }
    }

    /** Telefon hoparlörü ve bazı motorlar temel frekansı zayıf verir; katlarından yine bulunur. */
    @Test
    fun weakFundamentalIsStillFound() {
        val samples = FloatArray(36000) { i -> (2..10).sumOf { k -> sin(2 * PI * 115.0 * k * i / 24000) / k }.toFloat() * 0.2f }
        assertEquals(115.0, VoicePitch.hertz(samples, 24000)!!, 5.0)
    }

    @Test
    fun silenceAndNoiseHaveNoFrequency() {
        assertNull(VoicePitch.hertz(FloatArray(24000), 24000))
        val random = Random(7)
        assertNull(VoicePitch.hertz(FloatArray(24000) { random.nextFloat() - 0.5f }, 24000))
        assertNull(VoicePitch.hertz(FloatArray(100), 24000))
        assertNull(VoicePitch.gender(null))
    }

    @Test
    fun wavIsMeasuredAndBrokenFilesAreRefused() {
        val sample = VoicePitch.measure(wav(speech(210.0)))!!
        assertEquals(1500, sample.milliseconds)
        assertEquals(VoiceGender.FEMALE, VoicePitch.gender(sample.hertz))
        assertEquals(VoiceGender.MALE, VoicePitch.gender(VoicePitch.measure(wav(speech(111.0)))!!.hertz))
        assertNull(VoicePitch.gender(165.0))
        assertNull(VoicePitch.measure(ByteArray(10)))
        assertNull(VoicePitch.measure(wav(FloatArray(0))))
    }

    private val store = HashMap<String, String>()
    private fun voices() = PhoneVoices({ store[it] }, { name, value -> store[name] = value })
    /** Google'ın Türkçe sesleri: varsayılan ad, belirli bir sesin (mfm) takma adı. */
    private val google = mapOf("tr-TR-language" to 216.0, "tr-tr-x-ama-local" to 140.0, "tr-tr-x-cfs-local" to 242.0,
        "tr-tr-x-efu-local" to 208.0, "tr-tr-x-mfm-local" to 216.0, "tr-tr-x-tmc-local" to 111.0)

    private fun measureAll(voices: PhoneVoices, hertz: Map<String, Double> = google): List<String> {
        val asked = ArrayList<String>()
        while (true) {
            val name = voices.next() ?: return asked
            asked.add(name)
            voices.learned(name, hertz[name]?.let { wav(speech(it)) })
        }
    }

    /** Google Play yorumu: "her ses kadın sesi, değiştirsem bile kadın sesi" (varsayılan ses kadın, erkekler kullanılmıyordu). */
    @Test
    fun maleCharactersGetTheInstalledMaleVoices() {
        val voices = voices()
        voices.update("google", "tr-TR-language", google.keys.toList().reversed())
        // Ölçülene kadar varsayılan ses, orta karar tonla.
        assertEquals(SystemVoiceChoice("tr-TR-language", 0.7f, 0.95f), SystemVoices.choose(DubbingVoice.MALE_1, voices.known))
        measureAll(voices)
        assertEquals("tr-tr-x-tmc-local", SystemVoices.choose(DubbingVoice.MALE_1, voices.known).id)
        assertEquals("tr-tr-x-ama-local", SystemVoices.choose(DubbingVoice.MALE_2, voices.known).id)
        // Takma ad ayrı kişi sayılmaz: üç kadın türü üç ayrı ses, tonlarına dokunulmaz.
        val women = listOf(DubbingVoice.FEMALE_1, DubbingVoice.FEMALE_2, DubbingVoice.FEMALE_3).map { SystemVoices.choose(it, voices.known) }
        assertEquals(setOf("tr-tr-x-cfs-local", "tr-tr-x-efu-local", "tr-tr-x-mfm-local"), women.map { it.id }.toSet())
        assertTrue(women.all { it.pitch == 1f && it.rate == 1f })
        assertNull(SystemVoices.missingGender(voices.known))
    }

    @Test
    fun voicesAreMeasuredOnceAndOnlyTheDefaultIsCheckedAgain() {
        val first = voices()
        first.update("google", "tr-TR-language", google.keys.toList())
        assertEquals(google.keys.toList(), measureAll(first))
        first.update("google", "tr-TR-language", google.keys.toList())
        assertNull(first.next())
        val second = voices()
        second.update("google", "tr-TR-language", google.keys.toList())
        assertEquals("tr-tr-x-tmc-local", SystemVoices.choose(DubbingVoice.MALE_1, second.known).id)
        assertEquals(listOf("tr-TR-language"), measureAll(second))
        // Başka motorun aynı adlı sesi ayrı ölçülür.
        second.update("samsung", null, listOf("tr-tr-x-ama-local"))
        assertEquals(listOf("tr-tr-x-ama-local"), measureAll(second))
    }

    @Test
    fun onlyVoiceBeingFemaleIsReported() {
        val voices = voices()
        voices.update("motor", "kadın", listOf("kadın"))
        assertNull(SystemVoices.missingGender(voices.known))
        measureAll(voices, mapOf("kadın" to 215.0))
        assertEquals(VoiceGender.MALE, SystemVoices.missingGender(voices.known))
        assertEquals(SystemVoiceChoice("kadın", 0.58f, 0.95f), SystemVoices.choose(DubbingVoice.MALE_1, voices.known))
    }

    /** Listede görünüp okuyamayan ses seçilirse karakter hiç konuşmazdı. */
    @Test
    fun voiceThatCannotSpeakIsNotUsed() {
        val voices = voices()
        voices.update("motor", "a", listOf("a", "bozuk"))
        assertEquals(listOf("a", "bozuk"), measureAll(voices, mapOf("a" to 215.0)))
        assertEquals(listOf("a"), voices.known.map { it.id })
        // Ses verisi silinince liste boşalır: telefonun varsayılan sesi, cinsiyeti bilinmiyor.
        voices.update("motor", null, emptyList())
        assertEquals(SystemVoiceChoice(null, 0.7f, 0.95f), SystemVoices.choose(DubbingVoice.MALE_1, voices.known))
        assertNull(SystemVoices.missingGender(voices.known))
    }
}
