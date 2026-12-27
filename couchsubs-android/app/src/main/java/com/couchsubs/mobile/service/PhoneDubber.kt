// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.service

import android.content.Context
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import android.speech.tts.Voice
import android.util.Log
import com.couchsubs.mobile.core.DubbingOutput
import com.couchsubs.mobile.core.DubbingVoice
import com.couchsubs.mobile.core.SpokenLine
import com.couchsubs.mobile.core.SubtitleServer
import com.couchsubs.mobile.core.SystemVoiceChoice
import com.couchsubs.mobile.core.SystemVoices
import com.couchsubs.mobile.core.VoiceCast
import com.couchsubs.mobile.core.VoiceGender
import com.couchsubs.mobile.translation.TranslationLog
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.io.File
import java.util.Locale
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

/**
 * Telefonda Türkçe dublaj: çeviri telefonun kendi Türkçe sesiyle (TextToSpeech) okunur. iPhone PhoneDubber ve Windows'taki
 * "Hızlı" dublajla aynı: indirme yok, karakterler telefondaki seslerle, ses yetmezse ton ve hızla ayrılır ([SystemVoices]),
 * ses atamaları ([VoiceCast]) masaüstüyle aynı kural. Ses ya bu telefondan çalar ya da WAV olarak TV uygulamasına gider
 * ([SubtitleServer.sendSpeech]). Yeni altyazı gelince eski cümleler kesilir: dublaj hep ekrandaki altyazıyı söyler.
 */
class PhoneDubber(context: Context) {
    private val appContext = context.applicationContext
    private val worker = Executors.newSingleThreadExecutor { Thread(it, "CouchSubs dubbing").apply { isDaemon = true } }
    private val generation = AtomicInteger()
    private val ready = CountDownLatch(1)
    @Volatile private var turkish = false
    /** Türkçe sesler ve ölçülen cinsiyetleri (yalnız [worker]'da değişir). */
    private val voices: PhoneVoices
    private var engineVoices = emptyMap<String, Voice>()
    private var selected: String? = null
    private var listedAt = 0L
    /** Liste ilk konuşmadan önce ve [refreshVoices] ile yeniden okunur. */
    @Volatile private var stale = true
    private val missing = MutableStateFlow<VoiceGender?>(null)
    /** Telefonda hiç Türkçe sesi olmayan cinsiyet; seslendirme kartında not yazılır. */
    val missingVoice: StateFlow<VoiceGender?> = missing
    private val done = java.util.concurrent.ConcurrentHashMap<String, CountDownLatch>()
    private val tts: TextToSpeech = TextToSpeech(appContext) { status ->
        if (status == TextToSpeech.SUCCESS) turkish = setTurkish()
        ready.countDown()
    }

    /** Altyazı sunucusu (çeviri sürerken); yoksa TV'ye ses gitmez. */
    @Volatile var server: SubtitleServer? = null
    /** Yeni bir karaktere ses verildi; ayarlara kaydedilir (JSON, bkz. [VoiceCast.toJson]). */
    @Volatile var onCastChanged: ((String) -> Unit)? = null
    /** Ses atamaları: ayarlardaki JSON değişince yeniden okunur; tireli konuşmanın sırası oturum boyunca korunur. */
    private var cast = VoiceCast()
    private var castJson: String? = null

    init {
        val saved = appContext.getSharedPreferences("dubbing-voices", Context.MODE_PRIVATE)
        voices = PhoneVoices({ saved.getString(it, null) }, { name, value -> saved.edit().putString(name, value).apply() })
        tts.setOnUtteranceProgressListener(object : UtteranceProgressListener() {
            override fun onStart(utteranceId: String?) {}
            override fun onDone(utteranceId: String?) { utteranceId?.let { done.remove(it)?.countDown() } }
            @Deprecated("Deprecated in Java")
            override fun onError(utteranceId: String?) { utteranceId?.let { done.remove(it)?.countDown() } }
            override fun onError(utteranceId: String?, errorCode: Int) { utteranceId?.let { done.remove(it)?.countDown() } }
            override fun onStop(utteranceId: String?, interrupted: Boolean) { utteranceId?.let { done.remove(it)?.countDown() } }
        })
    }

    /** Telefonda Türkçe ses var mı (yoksa ayarlarda ses paketinin nereden ekleneceği yazar). */
    fun hasTurkishVoice(): Boolean {
        ready.await(2, TimeUnit.SECONDS)
        return turkish
    }

    private fun setTurkish(): Boolean = try {
        tts.setLanguage(Locale.forLanguageTag("tr-TR")) >= TextToSpeech.LANG_AVAILABLE
    } catch (error: Exception) {
        false
    }

    /** Seslendirme kartı açılınca ve uygulamaya dönülünce: ses listesi yeniden okunur, bilinmeyen sesler ölçülür. */
    fun refreshVoices() {
        val number = generation.get()
        stale = true
        worker.execute {
            if (!ready.await(5, TimeUnit.SECONDS) || generation.get() != number) return@execute
            listVoices()
            measureVoices(number)
        }
    }

    fun speak(lines: List<SpokenLine>, castJson: String?, output: DubbingOutput) {
        if (lines.isEmpty()) return
        stop()
        val number = generation.get()
        val queue = lines.takeLast(BACKLOG)
        worker.execute {
            if (castJson != this.castJson) {
                cast = VoiceCast.fromJson(castJson)
                this.castJson = castJson
            }
            run(number, queue, output)
            measureVoices(number)
        }
    }

    /** Ayarlardaki "Dinle": deneme cümlesi her zaman bu telefondan çalar. */
    fun preview(voice: DubbingVoice) {
        stop()
        val number = generation.get()
        worker.execute {
            if (!ready.await(5, TimeUnit.SECONDS) || generation.get() != number) return@execute
            use(voice)
            perform(number, "preview-$number") { id -> tts.speak(PREVIEW, TextToSpeech.QUEUE_FLUSH, null, id) }
            measureVoices(number)
        }
    }

    fun stop() {
        generation.incrementAndGet()
        runCatching { tts.stop() }
        done.values.forEach { it.countDown() }
        done.clear()
        server?.stopSpeech()
    }

    private fun run(number: Int, lines: List<SpokenLine>, output: DubbingOutput) {
        if (!ready.await(5, TimeUnit.SECONDS)) return
        for (line in lines) {
            if (generation.get() != number) return
            val before = cast.assignments
            val voice = cast.voiceFor(line)
            if (cast.assignments != before) cast.toJson().let { json -> castJson = json; onCastChanged?.invoke(json) }
            use(voice)
            val name = "line-$number-${System.nanoTime()}"
            when (output) {
                DubbingOutput.PHONE -> perform(number, name) { id -> tts.speak(line.turkish, TextToSpeech.QUEUE_ADD, null, id) }
                DubbingOutput.TV -> {
                    val file = File(appContext.cacheDir, "speech.wav")
                    if (!perform(number, name) { id -> tts.synthesizeToFile(line.turkish, null, file, id) }) continue
                    if (generation.get() != number) return
                    val wav = runCatching { file.readBytes() }.getOrNull() ?: continue
                    val milliseconds = wavDurationMs(wav) ?: continue
                    server?.sendSpeech(wav, milliseconds)
                    // TV sesi ağdan alıp çalmaya biraz geç başlar; sıradaki cümle bunu kesmesin.
                    sleepUnlessStopped(number, milliseconds + 250L)
                }
            }
        }
    }

    /** Cümleyi motora verip bitmesini bekler; [stop] araya girerse hemen döner. Motor kabul etmezse false. */
    private fun perform(number: Int, id: String, start: (String) -> Int): Boolean {
        val finished = CountDownLatch(1).also { done[id] = it }
        if (start(id) != TextToSpeech.SUCCESS) { done.remove(id); return false }
        // Durdurma tam bu sırada geldiyse az önce verilen cümle ondan sonraya kalmıştır.
        if (generation.get() != number) { done.remove(id); runCatching { tts.stop() } } else finished.await(30, TimeUnit.SECONDS)
        return true
    }

    /** Sıradaki cümlenin sesi, tonu ve hızı. Motorun seçemediği ses listeden düşer, sıradaki denenir. */
    private fun use(voice: DubbingVoice) {
        // Kullanıcı çalışırken ses ekleyip silebilir; hiç ses yoksa (ilk konuşmada iniyor olabilir) daha sık bakılır.
        val age = System.nanoTime() / 1_000_000_000 - listedAt
        if (stale || age > if (voices.known.isEmpty()) 60 else 600) listVoices()
        var choice: SystemVoiceChoice
        while (true) {
            choice = SystemVoices.choose(voice, voices.known)
            val id = choice.id ?: break
            if (select(id)) break
            voices.drop(id)
        }
        if (choice.id == null && selected != null) { setTurkish(); selected = null }
        tts.setPitch(choice.pitch)
        tts.setSpeechRate(choice.rate)
    }

    private fun select(id: String): Boolean {
        if (id == selected) return true
        val voice = engineVoices[id] ?: return false
        if (runCatching { tts.setVoice(voice) }.getOrDefault(TextToSpeech.ERROR) != TextToSpeech.SUCCESS) return false
        selected = id
        return true
    }

    private fun listVoices() {
        stale = false
        listedAt = System.nanoTime() / 1_000_000_000
        turkish = setTurkish()
        selected = null
        val default = runCatching { tts.voice?.name }.getOrNull()
        engineVoices = runCatching { tts.voices.orEmpty().filter(::usable).associateBy { it.name } }.getOrDefault(emptyMap())
        voices.update(runCatching { tts.defaultEngine }.getOrNull().orEmpty(), default, engineVoices.keys.toList())
        missing.value = SystemVoices.missingGender(voices.known)
    }

    /** Türkçe, telefonda yüklü ve ağ istemeyen ses. */
    private fun usable(voice: Voice): Boolean = runCatching {
        voice.locale.isO3Language == "tur" && !voice.isNetworkConnectionRequired &&
            voice.features?.contains(TextToSpeech.Engine.KEY_FEATURE_NOT_INSTALLED) != true
    }.getOrDefault(false)

    /**
     * Android sesin cinsiyetini söylemez: bilinmeyen her ses örnek cümleyi duyulmadan dosyaya okur, temel frekansı ölçülür
     * ve saklanır. Konuşma bitmişken yapılır; yeni altyazı gelince ([generation]) hemen bırakılır, kalanı sonra ölçülür.
     */
    private fun measureVoices(number: Int) {
        var changed = false
        while (generation.get() == number) {
            val name = voices.next() ?: break
            val file = File(appContext.cacheDir, "voice-sample.wav")
            file.delete()
            val wav = if (!select(name)) null else {
                tts.setPitch(1f)
                tts.setSpeechRate(1f)
                perform(number, "sample-$number-${System.nanoTime()}") { id -> tts.synthesizeToFile(PREVIEW, null, file, id) }
                // Yarıda kesilen örnek yanlış ölçülür; sonuç sayılmaz.
                if (generation.get() != number) break
                runCatching { file.readBytes() }.getOrNull()
            }
            voices.learned(name, wav)
            changed = true
        }
        File(appContext.cacheDir, "voice-sample.wav").delete()
        missing.value = SystemVoices.missingGender(voices.known)
        if (changed) TranslationLog.write("seslendirme sesleri: " +
            voices.known.joinToString { "${it.id} ${it.hertz?.let { hertz -> "${hertz.toInt()} Hz" } ?: "ölçülemedi"}" })
    }

    private fun sleepUnlessStopped(number: Int, milliseconds: Long) {
        val until = System.currentTimeMillis() + milliseconds
        while (generation.get() == number && System.currentTimeMillis() < until) Thread.sleep(50)
    }

    companion object {
        private const val TAG = "CouchSubsDubbing"
        /** Bekleyen en çok cümle (masaüstüyle aynı): fazlası eskiden başlayarak atlanır. */
        const val BACKLOG = 3
        const val PREVIEW = "Merhaba, oyundaki karakterleri Türkçe seslendireceğim."

        /** RIFF/WAVE başlığından süre (ms); PCM değilse ya da başlık bozuksa null. */
        fun wavDurationMs(wav: ByteArray): Int? {
            fun int(at: Int) = (wav[at].toInt() and 0xff) or ((wav[at + 1].toInt() and 0xff) shl 8) or
                ((wav[at + 2].toInt() and 0xff) shl 16) or ((wav[at + 3].toInt() and 0xff) shl 24)
            if (wav.size < 44 || String(wav, 0, 4, Charsets.US_ASCII) != "RIFF" || String(wav, 8, 4, Charsets.US_ASCII) != "WAVE") return null
            var at = 12
            var byteRate = 0
            while (at + 8 <= wav.size) {
                val id = String(wav, at, 4, Charsets.US_ASCII)
                val size = int(at + 4)
                if (id == "fmt " && at + 16 <= wav.size) byteRate = int(at + 16)
                if (id == "data") {
                    if (byteRate <= 0) return null
                    val bytes = minOf(size.toLong() and 0xffffffffL, (wav.size - at - 8).toLong())
                    return (bytes * 1000 / byteRate).toInt()
                }
                at += 8 + size
                if (size < 0) return null
            }
            Log.w(TAG, "WAV: veri parçası yok")
            return null
        }
    }
}
