// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.remoteplay

/**
 * PS5 "Remote Play already in use" dediğinde ekranda ne yazılacağı (#1920; Mac/iPhone ve Windows'taki InUseRetry ile aynı kural).
 * Uygulama inUse kopmasında kendiliğinden yeniden dener (8, 16, 32 sn); reddin nedeni çoğu zaman kendi eski oturumumuzdur.
 * Eskiden ilk denemeden itibaren "başka bir Remote Play bağlantısında" yazıyordu, kullanıcı çeviriyi durduruyordu
 * (CS-K9DAPN). İlk [RELEASING_TRIES] inUse kopmasında "PS5 önceki bağlantıyı kapatıyor" denir; ardı ardına daha çok gelirse
 * eski açıklayıcı metin görünür. Akış kurulunca ya da başka nedenli kopmada sayım baştan başlar.
 */
class InUseRetry {
    enum class Event { CONNECTING, STREAMING, IN_USE, OTHER_DISCONNECT }

    /** Akıştan ya da başka nedenli kopmadan beri ardı ardına gelen inUse kopması sayısı. */
    var count = 0
        private set

    @Synchronized fun reset() { count = 0 }

    @Synchronized fun note(event: Event) {
        when (event) {
            Event.CONNECTING -> Unit
            Event.IN_USE -> count++
            Event.STREAMING, Event.OTHER_DISCONNECT -> count = 0
        }
    }

    /** inUse yeniden denemesi sürüyor ve büyük olasılıkla PS5 kendi eski oturumumuzu kapatıyor. */
    val releasing: Boolean @Synchronized get() = count in 1..RELEASING_TRIES

    companion object {
        /** Bu kadar inUse kopmasına dek "önceki bağlantı kapanıyor" denir (bekleme 8 + 16 + 32 sn ≈ 1 dk). */
        const val RELEASING_TRIES = 3

        fun eventOf(state: SessionState): Event = when (state) {
            SessionState.Connecting -> Event.CONNECTING
            SessionState.Streaming -> Event.STREAMING
            is SessionState.Disconnected -> if (state.kind == DisconnectKind.IN_USE) Event.IN_USE else Event.OTHER_DISCONNECT
        }
    }
}
