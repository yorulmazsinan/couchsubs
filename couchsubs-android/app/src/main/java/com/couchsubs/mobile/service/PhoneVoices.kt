// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.service

import com.couchsubs.mobile.core.SystemVoice
import com.couchsubs.mobile.core.VoicePitch
import kotlin.math.abs

/**
 * Telefonun Türkçe sesleri ve ölçülen cinsiyetleri. Motorla [PhoneDubber] konuşur; burada yalnız liste, ölçüm sonuçları ve
 * saklama var (JVM'de sınanır). Ölçüm ses başına bir kez yapılıp saklanır; varsayılan ses kullanıcının telefon
 * ayarlarından değiştirebildiği bir takma ad olabildiği için ("tr-TR-language") uygulama her açıldığında yeniden ölçülür.
 * Yalnız dublaj iş parçacığında kullanılır; [known] her yerden okunabilir.
 */
class PhoneVoices(private val read: (String) -> String?, private val write: (String, String) -> Unit) {
    private var engine = ""
    private var default: String? = null
    private var names = emptyList<String>()
    private val measured = HashMap<String, VoicePitch.Sample>()
    private val fresh = HashSet<String>()
    private val broken = HashSet<String>()

    /** Konuşulabilen sesler, varsayılan başta; aynı kişi iki adla geliyorsa bir kez. */
    @Volatile var known: List<SystemVoice> = emptyList()
        private set

    /** Motorun şu anki listesi: yüklü, ağ istemeyen Türkçe sesler ve varsayılanın adı. */
    fun update(engine: String, default: String?, installed: List<String>) {
        if (engine != this.engine) {
            measured.clear(); fresh.clear(); broken.clear()
            this.engine = engine
        }
        this.default = default
        // Motor listeyi sırasız verir; karakterin sesi her açılışta aynı kalsın.
        names = listOfNotNull(default?.takeIf { it in installed }) + (installed - default).filterNotNull().distinct().sorted()
        for (name in names) if (name !in measured) saved(name)?.let { measured[name] = it }
        rebuild()
    }

    /** Ölçülecek sıradaki ses; yoksa null. */
    fun next(): String? = names.firstOrNull { it !in broken && it !in fresh && (it == default || it !in measured) }

    /** Örnek cümlenin sonucu. Ses dosyası çıkmadıysa o ses kullanılmaz: karakter hiç konuşmazdı. */
    fun learned(name: String, wav: ByteArray?) {
        val sample = wav?.let { VoicePitch.measure(it) } ?: return drop(name)
        fresh.add(name)
        measured[name] = sample
        write("$engine|$name", "${sample.hertz ?: 0.0};${sample.milliseconds}")
        rebuild()
    }

    /** Motor bu sesi seçemedi ya da okuyamadı: uygulama kapanana kadar listeden çıkar. */
    fun drop(name: String) {
        broken.add(name)
        rebuild()
    }

    private fun saved(name: String): VoicePitch.Sample? {
        val (hertz, milliseconds) = read("$engine|$name")?.split(';')?.takeIf { it.size == 2 } ?: return null
        return VoicePitch.Sample(hertz.toDoubleOrNull()?.takeIf { it > 0 }, milliseconds.toIntOrNull() ?: return null)
    }

    private fun rebuild() {
        val people = ArrayList<String>()
        for (name in names) {
            if (name in broken) continue
            val same = people.indexOfFirst { samePerson(it, name) }
            when {
                same < 0 -> people.add(name)
                // Varsayılanın asıl adı biliniyorsa o kullanılır: varsayılan sonradan değişse de karakterin sesi değişmez.
                people[same] == default -> people[same] = name
            }
        }
        known = people.map { name -> SystemVoice(name, VoicePitch.gender(measured[name]?.hertz), measured[name]?.hertz) }
    }

    /** Aynı cümleyi aynı frekans ve sürede okuyan iki ad aynı kişidir (Google'da varsayılan ses ile "…-mfm-local"). */
    private fun samePerson(one: String, other: String): Boolean {
        val a = measured[one] ?: return false
        val b = measured[other] ?: return false
        val hertz = a.hertz ?: return false
        return abs(hertz - (b.hertz ?: return false)) <= hertz * 0.01 && abs(a.milliseconds - b.milliseconds) <= a.milliseconds * 0.01
    }
}
