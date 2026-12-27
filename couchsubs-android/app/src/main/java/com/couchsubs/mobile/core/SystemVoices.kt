// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

enum class VoiceGender { FEMALE, MALE }

val DubbingVoice.gender: VoiceGender get() = if (female) VoiceGender.FEMALE else VoiceGender.MALE

/** Telefonun konuşabildiği bir Türkçe ses. Android sesin cinsiyetini söylemez; [hertz] ölçülür ([VoicePitch]). */
data class SystemVoice(val id: String, val gender: VoiceGender?, val hertz: Double? = null)

/**
 * Bir dublaj sesinin telefondaki karşılığı: hangi ses, hangi ton ve hız (1 = sesin kendisi). [id] null: telefonun
 * varsayılan Türkçe sesi (ses listesi okunamadı).
 */
data class SystemVoiceChoice(val id: String?, val pitch: Float, val rate: Float)

/**
 * Cihazın sesleri arasından seçim (ortak kural; Mac/iPhone SystemVoices.swift, Windows SystemVoices.cs; ortak deneme dosyası
 * fixtures/system-voices.json). Eskiden altı ses de telefonun varsayılan tek sesiydi, yalnız tonu değişiyordu; tonlar
 * erkek bir sese (Windows'taki Microsoft Tolga) göre ayarlıydı. Google'ın varsayılan Türkçe sesi kadın olduğundan
 * telefonda her karakter kadın sesiyle konuşuyordu, yüklü erkek sesler hiç kullanılmıyordu (mağaza yorumları).
 */
object SystemVoices {
    /** Listenin ilk sesi cihazın varsayılanıdır. */
    fun choose(wanted: DubbingVoice, voices: List<SystemVoice>): SystemVoiceChoice {
        val slot = DubbingVoice.entries.filter { it.female == wanted.female }.indexOf(wanted)
        val own = ordered(voices.filter { it.gender == wanted.gender }, wanted.gender)
        if (own.isNotEmpty()) {
            // Ses başka bir türle paylaşılmıyorsa olduğu gibi konuşur; paylaşılıyorsa tonla ayrılır.
            val shared = (0 until 3).any { it != slot && it % own.size == slot % own.size }
            return choice(own[slot % own.size].id, if (shared) ownTone(wanted) else 1f to 1f)
        }
        // Bu cinsiyette ses yok: cinsiyeti bilinmeyen ses varsa orta karar, yoksa karşı cinsiyetten belirgin kaydırma.
        if (voices.isNotEmpty() && voices.all { it.gender != null }) return choice(voices[0].id, crossedTone(wanted))
        return choice(voices.firstOrNull { it.gender == null }?.id, unknownTone(wanted))
    }

    /**
     * Cihazda hiç bulunmayan cinsiyet (seslendirme kartındaki not). Liste boşsa ya da bir sesin cinsiyeti bilinmiyorsa
     * null: emin olunmayan şey yazılmaz.
     */
    fun missingGender(voices: List<SystemVoice>): VoiceGender? {
        if (voices.isEmpty() || voices.any { it.gender == null }) return null
        return VoiceGender.entries.firstOrNull { gender -> voices.none { it.gender == gender } }
    }

    private fun choice(id: String?, tone: Pair<Float, Float>) = SystemVoiceChoice(id, tone.first, tone.second)

    /**
     * "Erkek 1 (sakin, kalın)" en kalın erkek ses, "Kadın 1 (canlı)" en ince kadın ses olsun; frekansı bilinmeyen listede
     * cihazın sırası kalır.
     */
    private fun ordered(voices: List<SystemVoice>, gender: VoiceGender): List<SystemVoice> = when {
        voices.any { it.hertz == null } -> voices
        gender == VoiceGender.MALE -> voices.sortedBy { it.hertz }
        else -> voices.sortedByDescending { it.hertz }
    }

    /** Kendi cinsiyetinden tek (ya da paylaşılan) ses: küçük fark yeter. Erkek değerleri Tolga'da öteden beri kullanılanlar. */
    private fun ownTone(voice: DubbingVoice) = when (voice) {
        DubbingVoice.FEMALE_1 -> 1.2f to 1.08f
        DubbingVoice.FEMALE_2 -> 0.95f to 0.95f
        DubbingVoice.FEMALE_3 -> 1.08f to 1.05f
        DubbingVoice.MALE_1 -> 0.85f to 0.95f
        DubbingVoice.MALE_2 -> 1.05f to 1.15f
        DubbingVoice.MALE_3 -> 0.95f to 1.05f
    }

    /**
     * Karşı cinsiyetin sesinden: kadın değerleri Tolga'da öteden beri kullanılanlar; erkek değerleri 200-220 Hz'lik kadın
     * sesini 118-145 Hz'e indirir.
     */
    private fun crossedTone(voice: DubbingVoice) = when (voice) {
        DubbingVoice.FEMALE_1 -> 1.55f to 1.1f
        DubbingVoice.FEMALE_2 -> 1.4f to 1f
        DubbingVoice.FEMALE_3 -> 1.48f to 1.05f
        DubbingVoice.MALE_1 -> 0.58f to 0.95f
        DubbingVoice.MALE_2 -> 0.66f to 1.15f
        DubbingVoice.MALE_3 -> 0.62f to 1.05f
    }

    /** Cinsiyeti (henüz) bilinmeyen sesten: iki yönde de orta karar. */
    private fun unknownTone(voice: DubbingVoice) = when (voice) {
        DubbingVoice.FEMALE_1 -> 1.3f to 1.1f
        DubbingVoice.FEMALE_2 -> 1.15f to 1f
        DubbingVoice.FEMALE_3 -> 1.22f to 1.05f
        DubbingVoice.MALE_1 -> 0.7f to 0.95f
        DubbingVoice.MALE_2 -> 0.82f to 1.15f
        DubbingVoice.MALE_3 -> 0.76f to 1.05f
    }
}
