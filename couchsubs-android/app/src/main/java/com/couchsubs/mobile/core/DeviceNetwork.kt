// SPDX-License-Identifier: AGPL-3.0-only
// Telefonun kendi ağının (Wi-Fi ya da kablo) kopması. Kurallar iPhone/Mac'teki CouchSubsCore DeviceNetwork.swift ve
// Windows'taki CouchSubs.Core/DeviceNetwork.cs ile aynı; ortak deneme dosyası fixtures/device-network.json.
package com.couchsubs.mobile.core

/**
 * Bu cihazın ev ağı koptu mu, ne zaman döndü ve konsol bağlantısının kopması bundan mı (CS-FP6D4M).
 *
 * Telefonun Wi-Fi'ı her birkaç dakikada bir ~10 sn kesiliyordu; uygulama "Xbox bağlantısı koptu, Xbox'ı kabloyla bağlayın"
 * diyor, sessiz yeniden bağlanma hakkını (#1252) ağ henüz dönmeden harcıyor ve yayını durduruyordu. Karar görüntü
 * kesildikten ~12 sn sonra verilir, ağ o ana kadar dönmüş olabilir; bu yüzden son kesintinin başı ve sonu saklanır.
 */
class DeviceNetworkState {
    /** [returnedMs]: ağ döndüyse anı; hâlâ yoksa null. */
    data class Outage(val lostMs: Long, val returnedMs: Long? = null) {
        fun seconds(nowMs: Long): Long = ((returnedMs ?: nowMs) - lostMs).coerceAtLeast(0) / 1000
    }

    sealed class RetryStep {
        data object Ready : RetryStep()
        data class Wait(val ms: Long) : RetryStep()
        data object GiveUp : RetryStep()
    }

    /** Son kesinti. Kesintiler sırayla geldiği için karar yalnız sonuncuya bakar: o ilgisizse öncekiler de ilgisizdir. */
    var outage: Outage? = null
        private set

    /** Ağ en az bir kez görüldü. Adresi hiç okunamayan cihazda (ör. telefonun kendi erişim noktası) "ağ yok" denmez. */
    private var seen = false

    val isOffline: Boolean get() = outage?.let { it.returnedMs == null } ?: false

    /** [online]: cihazın ev ağında adresi var. Durum değiştiyse true. */
    fun update(online: Boolean, atMs: Long): Boolean {
        if (online) {
            seen = true
            if (!isOffline) return false
            outage = outage?.copy(returnedMs = atMs)
            return true
        }
        if (!seen || isOffline) return false
        outage = Outage(atMs)
        return true
    }

    /**
     * Bu kopma cihazın kendi ağından mı; öyleyse kesinti. [lastFrameMs]: bağlantının son karesi (kare gelmediyse ya da
     * [attemptMs]ten eskiyse sayılmaz), [attemptMs]: bağlantı denemesinin başı. Görüntü geldiyse kesinti son kare
     * sıralarında ya da sonra başlamış olmalı; gelmediyse deneme sürerken ağ yok olmalı.
     */
    fun cause(lastFrameMs: Long?, attemptMs: Long): Outage? {
        val last = outage ?: return null
        if (lastFrameMs == null || lastFrameMs < attemptMs)
            return last.takeIf { (it.returnedMs ?: Long.MAX_VALUE) >= attemptMs }
        if (last.lostMs >= lastFrameMs - LEAD_MS) return last
        // Görüntü "ağ yok" derken de geldi: okunan adresler konsola giden yolu göstermiyor. Ağ yeniden görülene dek sayılmaz.
        if (last.returnedMs == null) {
            outage = null
            seen = false
        }
        return null
    }

    /** Yeniden denemeden önce: ağ varsa hemen, yoksa dönene kadar (en çok [MAX_WAIT_MS]) beklenir. */
    fun retryStep(waitingSinceMs: Long, nowMs: Long): RetryStep {
        val last = outage ?: return RetryStep.Ready
        val returned = last.returnedMs
            ?: return if (nowMs - waitingSinceMs >= MAX_WAIT_MS) RetryStep.GiveUp else RetryStep.Wait(POLL_MS)
        val left = returned + RETURN_SETTLE_MS - nowMs
        return if (left > 0) RetryStep.Wait(left) else RetryStep.Ready
    }

    companion object {
        /**
         * Kesinti son kareden en çok bu kadar önce başlamış olabilir: son kareler arabellekten gelir, sistem bildirimi de
         * geciktiği için zamanlar tam örtüşmez.
         */
        const val LEAD_MS = 5000L

        /** Ağ döndükten sonra yeniden denemeden önce beklenen süre (adres var, yönlendirme ve DNS henüz hazır olmayabilir). */
        const val RETURN_SETTLE_MS = 2000L

        /** Ağ yokken adreslere bu aralıkla yeniden bakılır. */
        const val POLL_MS = 1000L

        /** Ağ bu sürede dönmezse yeniden bağlanma bırakılır (PS5'in ağ denemelerindeki 15 dk sınırıyla aynı). */
        const val MAX_WAIT_MS = 900_000L

        /**
         * Kopma bu cihazın ağından olduğunda Xbox'a sessiz yeniden bağlanma sınırı: [RETRY_WINDOW_MS] (30 dk) içinde en çok
         * bu kadar. Telefonun Wi-Fi'ı 1-2 dakikada bir gidip gelen kullanıcıda #1252'nin iki hakkı üç dakikada bitiyordu;
         * sınırsız da değildir, her deneme Xbox'ta "uzaktan yürütme" bildirimi çıkarır.
         */
        const val MAX_RETRIES = 10
        const val RETRY_WINDOW_MS = 1_800_000L

        // Günlük satırları (dört platformda aynı biçim).

        /** Kopma cihazın ağından: süre, ağın dönüp dönmediği ve kaçıncı yeniden bağlanma olduğu. */
        fun dropLine(seconds: Long, offline: Boolean, attempt: Int): String =
            "${consoleLine(seconds, offline)}; sessiz yeniden bağlanma hakkından düşülmedi ($attempt/$MAX_RETRIES)"

        /** PS5/PS4 kopması cihazın ağından (yeniden deneme kuralı değişmez, yalnız ekrandaki neden). */
        fun consoleLine(seconds: Long, offline: Boolean): String =
            "bu cihazın ağı koptu ($seconds sn${if (offline) ", henüz dönmedi" else ""}), kopma nedeni: cihazın ağı"

        fun returnedLine(seconds: Long): String = "bu cihazın ağı döndü ($seconds sn sonra); yeniden bağlanılıyor"

        const val LIMIT_LINE = "bu cihazın ağı ${RETRY_WINDOW_MS / 60_000} dk içinde $MAX_RETRIES kezden çok koptu: yeniden denenmiyor, yayın durdu"
        const val WAIT_LIMIT_LINE = "bu cihazın ağı ${MAX_WAIT_MS / 60_000} dk içinde dönmedi: yeniden denenmiyor, yayın durdu"
    }
}

/**
 * Sürecin ağ durumu. `SenderAddressWatcher` çalıştığı sürece besler (ayrı bir ağ dinleyicisi yoktur); izleyici yoksa ağ hep
 * var sayılır. Konsol oturumu karar verirken ve beklerken adreslere kendisi de yeniden baktırır: sistemin ağ bildirimi
 * kopmadan birkaç saniye sonra gelebiliyor.
 */
class DeviceNetwork(private val clock: () -> Long = { android.os.SystemClock.elapsedRealtime() }) {
    /** Kesintinin süresi (sn) ve ağ hâlâ yok mu. */
    data class Cause(val seconds: Long, val offline: Boolean)

    private val lock = Any()
    private var state = DeviceNetworkState()
    private var owner: Any? = null
    private var read: (() -> List<String>)? = null

    /** İzleyici başladı: ağ durumu onun okuduğu adreslerden bilinir. */
    fun attach(watcher: Any, read: () -> List<String>) {
        synchronized(lock) {
            owner = watcher
            this.read = read
            state = DeviceNetworkState()
        }
        refresh()
    }

    /** İzleyici durdu (yerine yenisi geçtiyse yenisine dokunulmaz). */
    fun detach(watcher: Any) = synchronized(lock) {
        if (owner !== watcher) return@synchronized
        owner = null
        read = null
        state = DeviceNetworkState()
    }

    /** Adreslere yeniden bakar. */
    fun refresh() {
        val (watched, read) = synchronized(lock) { owner to read }
        if (watched == null || read == null) return
        val online = runCatching(read).getOrDefault(emptyList()).isNotEmpty()
        synchronized(lock) { if (owner === watched) state.update(online, clock()) }
    }

    /** Bu kopma cihazın kendi ağından mı (bkz. [DeviceNetworkState.cause]). */
    fun cause(lastFrameMs: Long?, attemptMs: Long): Cause? {
        refresh()
        return synchronized(lock) { state.cause(lastFrameMs, attemptMs)?.let { Cause(it.seconds(clock()), it.returnedMs == null) } }
    }

    fun retryStep(waitingSinceMs: Long): DeviceNetworkState.RetryStep {
        refresh()
        return synchronized(lock) { state.retryStep(waitingSinceMs, clock()) }
    }

    val isOffline: Boolean get() = synchronized(lock) { state.isOffline }

    /** Son kesintinin süresi (sn). */
    val lastOutageSeconds: Long get() = synchronized(lock) { state.outage?.seconds(clock()) ?: 0 }

    val nowMs: Long get() = clock()

    companion object {
        val shared = DeviceNetwork()
    }
}

/**
 * PS5/PS4 oturumunun son kopması bu cihazın ağından mı. Yeniden deneme kuralı değişmez (PS5 oturumu ağ kopmasında zaten
 * 15 dk boyunca dener); yalnız ekranda ve TV notunda "PS5'e ulaşılamıyor" yerine doğru neden yazar.
 */
class DeviceNetworkDrop(private val network: DeviceNetwork = DeviceNetwork.shared) {
    enum class Event {
        CONNECTING, STREAMING,
        /** Nedeni ağ olabilecek kopma: PS5 bulunamadı, bağlantı koptu, görüntü durdu, denemeler tutmadı. */
        NETWORK_DROP,
        /** Nedeni PS5'in söylediği kopma (reddetti, kapattı, şifre istedi…). */
        OTHER_DISCONNECT,
    }

    /** Son kopma bu cihazın ağından. */
    @Volatile var active = false
        private set
    private var attemptMs = 0L
    private var wasStreaming = false

    @Synchronized fun reset() {
        active = false
        attemptMs = 0L
        wasStreaming = false
    }

    /** Yeni kopma cihazın ağındansa günlüğe yazılacak satır döner (aynı kesintinin sonraki denemelerinde null). */
    @Synchronized fun note(event: Event): String? {
        when (event) {
            Event.CONNECTING -> {
                attemptMs = network.nowMs
                wasStreaming = false
            }
            Event.STREAMING -> {
                wasStreaming = true
                active = false
            }
            Event.OTHER_DISCONNECT -> {
                wasStreaming = false
                active = false
            }
            Event.NETWORK_DROP -> {
                val cause = network.cause(if (wasStreaming) network.nowMs - PICTURE_STALL_MS else null, attemptMs)
                val known = active
                wasStreaming = false
                active = cause != null
                if (cause != null && !known) return DeviceNetworkState.consoleLine(cause.seconds, cause.offline)
            }
        }
        return null
    }

    companion object {
        /**
         * Görüntü bekçisi oturumu en geç bu kadar kare boşluğundan sonra kapatır (`PictureWatchdog`): akış sürerken kopan
         * bağlantının son karesi bundan eski değildir.
         */
        const val PICTURE_STALL_MS = 15_000L
    }
}
