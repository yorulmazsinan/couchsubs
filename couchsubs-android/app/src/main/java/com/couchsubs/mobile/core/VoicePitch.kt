// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import kotlin.math.sqrt

/**
 * Sesin temel frekansı (F0) ve buradan cinsiyeti. Android'de sesin cinsiyetini söyleyen bir alan yok, ses adları da
 * ("tr-tr-x-ama-local") söylemiyor; bu yüzden örnek cümle dosyaya okutulup ölçülür (bkz. PhoneVoices).
 */
object VoicePitch {
    /** Okunan örnek: ortanca temel frekans (bulunamadıysa null) ve süre. */
    data class Sample(val hertz: Double?, val milliseconds: Int)

    /**
     * Google'ın Türkçe seslerinde erkekler 111 ve 140, kadınlar 210-242 Hz. Aradaki dar bölge bilinmiyor sayılır: yanlış
     * cinsiyet söylemektense orta karar ton kullanılır.
     */
    fun gender(hertz: Double?): VoiceGender? = when {
        hertz == null -> null
        hertz <= 160 -> VoiceGender.MALE
        hertz >= 170 -> VoiceGender.FEMALE
        else -> null
    }

    /** 16 bit PCM WAV'ı ölçer (çok kanallıysa ilk kanal); biçim tanınmazsa ya da ses yoksa null. */
    fun measure(wav: ByteArray): Sample? {
        fun byte(at: Int) = wav[at].toInt() and 0xff
        fun short(at: Int) = byte(at) or (byte(at + 1) shl 8)
        fun int(at: Int) = short(at) or (short(at + 2) shl 16)
        fun tag(at: Int) = String(wav, at, 4, Charsets.US_ASCII)
        if (wav.size < 44 || tag(0) != "RIFF" || tag(8) != "WAVE") return null
        var at = 12
        var channels = 0
        var rate = 0
        var bits = 0
        while (at + 8 <= wav.size) {
            val size = int(at + 4)
            if (tag(at) == "fmt " && at + 24 <= wav.size) {
                channels = short(at + 10)
                rate = int(at + 12)
                bits = short(at + 22)
            }
            if (tag(at) == "data") {
                if (bits != 16 || channels < 1 || rate < 4000) return null
                val bytes = minOf(size.toLong() and 0xffffffffL, (wav.size - at - 8).toLong()).toInt()
                val frame = channels * 2
                val samples = FloatArray(bytes / frame) { short(at + 8 + it * frame).toShort() / 32768f }
                if (samples.isEmpty()) return null
                return Sample(hertz(samples, rate), (samples.size * 1000L / rate).toInt())
            }
            if (size < 0) return null
            at += 8 + size + (size and 1)
        }
        return null
    }

    /**
     * Ortanca temel frekans (60-400 Hz): 40 ms'lik pencereler 20 ms arayla özilintiyle ölçülür; sessiz ve ötümsüz
     * pencereler sayılmaz. Yeterli ötümlü pencere yoksa (sessizlik, gürültü) null.
     */
    fun hertz(input: FloatArray, inputRate: Int): Double? {
        // 8 kHz yeter; komşu örneklerin ortalaması tiz sesleri de süzer.
        val step = maxOf(1, inputRate / 8000)
        val samples = FloatArray(input.size / step) { i -> var sum = 0f; for (k in 0 until step) sum += input[i * step + k]; sum / step }
        val rate = inputRate.toDouble() / step
        val window = (rate * 0.04).toInt()
        val hop = (rate * 0.02).toInt()
        val shortest = (rate / 400).toInt()
        val longest = (rate / 60).toInt()
        val starts = (0 until samples.size - window - longest step hop).toList()
        val energy = starts.map { start -> energy(samples, start, window) }
        val threshold = (energy.maxOrNull() ?: 0.0) * 0.05
        if (threshold <= 1e-6) return null
        val found = ArrayList<Double>()
        val match = DoubleArray(longest - shortest + 1)
        for ((index, start) in starts.withIndex()) {
            if (energy[index] < threshold) continue
            for (lag in shortest..longest) {
                var product = 0.0
                for (i in start until start + window) product += samples[i] * samples[i + lag]
                match[lag - shortest] = product / sqrt(energy[index] * energy(samples, start + lag, window) + 1e-12)
            }
            val best = match.max()
            if (best < 0.6) continue
            // En yüksek tepe bazen iki kat uzun dönemdir; ona yakın ilk tepe asıl dönem.
            for (t in 1 until match.size - 1) {
                if (match[t] >= 0.9 * best && match[t] >= match[t - 1] && match[t] >= match[t + 1]) {
                    found.add(rate / (shortest + t))
                    break
                }
            }
        }
        if (found.size < MIN_WINDOWS) return null
        found.sort()
        return found[found.size / 2]
    }

    private fun energy(samples: FloatArray, start: Int, count: Int): Double {
        var sum = 0.0
        for (i in start until start + count) sum += samples[i] * samples[i]
        return sum
    }

    /** Karar için en az ötümlü pencere (0,2 sn konuşma). */
    private const val MIN_WINDOWS = 10
}
