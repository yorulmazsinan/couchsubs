// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

/**
 * Oturum sürerken PS5'ten hiçbir paket gelmiyor mu, ağa ne zaman duyuru yapılacak ve günlüğe ne yazılacak. Kurallar
 * Mac/iPhone'daki CouchSubsCore/ConsoleSilence.swift ve Windows'taki CouchSubs.Core/ConsoleSilence.cs ile aynı; ortak deneme
 * dosyası console-silence.json.
 *
 * #1862 (CS-BZBF6X, CS-HFK9J6): sorunsuz ~20 dakikadan sonra PS5'ten görüntü, UDP alındısı ve TCP'deki 5 sn'lik nabız aynı
 * anda kesiliyor; 15 sn sonra görüntü bekçisi oturumu kapatıyor ve PS5 ancak ağ taramasına yanıt veriyor. Aday neden:
 * konsolun sistemi (FreeBSD) bir cihazın MAC adresini 20 dakika saklar, süresi dolunca onu ağa yayınla (ARP) yeniden sorar.
 * Telefonun Wi-Fi'ı o yayınları kaçırırsa konsol telefona hiçbir şey gönderemez; telefonun paketleri konsola ulaştığı için
 * telefon tarafında bir sorun görünmez. Bu cihazın ağa yaptığı herhangi bir ARP yayını konsoldaki kaydı yeniler (FreeBSD
 * `in_arpinput`: soran cihazın kaydı varsa, başkası sorulsa da güncellenir). Yayını çekirdek, boş bir komşu adrese paket
 * gönderilince kendisi yapar ([NetworkNotice]).
 *
 * Duyuru oturum sürerken birkaç dakikada bir, konsol susunca hemen ve birkaç kez daha yapılır. Görüntü bekçisi ve yeniden
 * bağlanma değişmez: konsol dönmezse oturum eskisi gibi 15. saniyede yeniden kurulur.
 */
class ConsoleSilence {
    companion object {
        /** Bu süredir hiçbir paket gelmiyorsa konsol susmuş sayılır. Görüntü saniyede 30-60 kare gelir; nabız 5 sn'de bir. */
        const val SILENT_MS = 2000L
        /** Konsol sustuktan sonra duyuruların anları (son paketten beri). Sonuncusu bekçinin 15 sn'sinden öncedir. */
        val RECOVERY_STEPS = listOf(2000L, 4000L, 7000L, 11_000L)
        /** Oturum bağlandıktan sonraki ilk duyuru: konsoldaki kayıt oturumdan önce alınmış, süresi dolmak üzere olabilir. */
        const val FIRST_NOTICE_MS = 5000L
        /** Oturum sürerken duyuru aralığı; konsolun 20 dakikasının çok altında, bir ikisi yolda kaybolsa da yeter. */
        const val NOTICE_EVERY_MS = 240_000L
        /** Konsoldan paket geldiği hâlde bu süredir görüntü yoksa günlüğe yazılır (eski paket hatası bu türdendi, CS-DY6UMK). */
        const val PICTURE_LOST_MS = 5000L
        /** Nabız (5 sn'de bir) bu süredir gelmediyse sürmüyor sayılır. */
        const val HEARTBEAT_LOST_MS = 12_000L
        /** Bakma aralığı; konsol susmuşken sıklaşır, böylece dönüş anı günlükte ~0,2 sn doğrulukla yazılır. */
        const val POLL_MS = 500L
        const val SILENT_POLL_MS = 200L

        private fun heartbeat(ages: Ages) = ages.heartbeatMs?.let { "son nabız $it ms önce" } ?: "nabız hiç gelmedi"

        private fun second(at: Long, connectedAt: Long) = maxOf(0L, at - connectedAt) / 1000
    }

    /**
     * Son olaylardan beri geçen süreler (ms); null: hiç olmadı ya da bilinmiyor. [receivedMs]: konsoldan gelen son paket (UDP ya
     * da denetim bağlantısı, hangisi yeniyse). [pictureMs]: çözülen son görüntü; bu oturumda henüz görüntü gelmediyse null.
     */
    data class Ages(val receivedMs: Long?, val heartbeatMs: Long?, val pictureMs: Long?)

    /** Oturumun bağlandığı an; bağlı değilken null. */
    private var connectedAt: Long? = null
    /** Sıradaki düzenli duyuru. */
    private var nextNotice = 0L
    /** Bu oturumda yapılabilen son duyuru. */
    private var lastNotice: Long? = null
    /** Düzenli duyurunun günlüğe yazılan son sonucu ("" yapıldı, yoksa nedeni); aynı sonuç yinelenmez. */
    private var reported: String? = null
    /** Konsol susmuşken gelen son paketin anı; susmamışken null. */
    private var silentSince: Long? = null
    /** Bu sessizlikte sıradaki duyuru adımı, yapılabilen duyuru sayısı ve sonuncusunun anı. */
    private var step = 0
    private var notices = 0
    private var noticeAt: Long? = null
    /** Konsol sessizlikten döndüğünde: görüntü hemen gelmez (anahtar kare beklenir), süre buradan sayılır. */
    private var returnedAt: Long? = null
    /** Görüntü kesik, konsol konuşuyorken gelen son görüntünün anı. */
    private var pictureLostSince: Long? = null

    /** Bir sonraki bakışa kadar beklenecek süre (ms). */
    val nextPollMs: Long get() = if (silentSince == null) POLL_MS else SILENT_POLL_MS

    /** Oturum bağlandı. */
    fun connected(nowMs: Long) {
        reset()
        connectedAt = nowMs
        nextNotice = nowMs + FIRST_NOTICE_MS
    }

    /**
     * Oturum sürerken düzenli bakış. [notice]: ağa duyuru yapar; yapılamadıysa nedeni, yapıldıysa null. Dönen satırlar günlüğe
     * yazılır.
     */
    fun tick(nowMs: Long, ages: Ages, notice: () -> String?): List<String> {
        val began = connectedAt ?: return emptyList()
        val received = ages.receivedMs
        if (received != null && received >= SILENT_MS) return silent(nowMs, received, ages, began, notice)
        val lines = mutableListOf<String>()
        val since = silentSince
        if (since != null && received != null) {
            lines += returnedLine(nowMs - received, since)
            silentSince = null
            returnedAt = nowMs
        }
        picture(nowMs, ages, began)?.let { lines += it }
        if (nowMs >= nextNotice) {
            val failure = notice()
            noted(nowMs, failure)
            if (reported != failure.orEmpty()) {
                reported = failure.orEmpty()
                lines += if (failure == null) "PS5 için ağa duyuru: oturum sürerken ${NOTICE_EVERY_MS / 60_000} dakikada bir"
                    else "PS5 için ağa duyuru yapılamıyor: $failure"
            }
        }
        return lines
    }

    /** Oturum kapandı (bekçi, PS5 ya da kullanıcı). Konsol o sırada susmuşsa günlük satırı. */
    fun ended(nowMs: Long): String? {
        val since = silentSince
        val line = if (connectedAt == null || since == null) null
            else "PS5 sessizken oturum kapandı: ${nowMs - since} ms'dir paket gelmiyordu ($notices duyuru yanıtsız)"
        reset()
        return line
    }

    private fun reset() {
        connectedAt = null
        nextNotice = 0
        lastNotice = null
        reported = null
        silentSince = null
        step = 0
        notices = 0
        noticeAt = null
        returnedAt = null
        pictureLostSince = null
    }

    private fun silent(nowMs: Long, received: Long, ages: Ages, began: Long, notice: () -> String?): List<String> {
        val begins = silentSince == null
        if (begins) {
            silentSince = nowMs - received
            step = 0
            notices = 0
            noticeAt = null
        }
        if (step >= RECOVERY_STEPS.size || received < RECOVERY_STEPS[step]) return emptyList()
        // Bakış geciktiyse (kuyruk meşguldü) kaçan adımlar art arda yapılmaz.
        while (step < RECOVERY_STEPS.size && received >= RECOVERY_STEPS[step]) step++
        val before = lastNotice?.let { "önceki duyuru ${(nowMs - it) / 1000} sn önce" } ?: "önceki duyuru yok"
        val failure = notice()
        noted(nowMs, failure)
        if (failure == null) {
            notices++
            noticeAt = nowMs
        }
        if (!begins) return emptyList()
        return listOf("PS5 sustu: görüntü ve nabız birlikte kesildi (son paket $received ms önce, ${heartbeat(ages)}); " +
            "oturumun ${second(nowMs - received, began)}. saniyesi; $before; " +
            if (failure == null) "ağa duyuru yapıldı" else "ağa duyuru yapılamadı: $failure")
    }

    private fun noted(nowMs: Long, failure: String?) {
        nextNotice = nowMs + NOTICE_EVERY_MS
        if (failure == null) lastNotice = nowMs
    }

    private fun returnedLine(back: Long, since: Long) = "PS5 ${maxOf(0L, back - since)} ms sonra döndü (" +
        (noticeAt?.let { "duyurudan ${maxOf(0L, back - it)} ms sonra, $notices duyuru" } ?: "duyuru yapılamamıştı") + ")"

    /** Görüntünün konsol konuşurken kesilmesi ve dönmesi. */
    private fun picture(nowMs: Long, ages: Ages, began: Long): String? {
        val received = ages.receivedMs ?: return null
        val picture = ages.pictureMs ?: return null
        pictureLostSince?.let { since ->
            if (picture >= PICTURE_LOST_MS) return null
            pictureLostSince = null
            return "Görüntü ${maxOf(0L, nowMs - picture - since)} ms sonra döndü"
        }
        if (minOf(picture, returnedAt?.let { nowMs - it } ?: picture) < PICTURE_LOST_MS) return null
        pictureLostSince = nowMs - picture
        val beating = ages.heartbeatMs != null && ages.heartbeatMs < HEARTBEAT_LOST_MS
        return (if (beating) "Görüntü kesildi, PS5'in nabzı sürüyor" else "Görüntü kesildi, PS5'ten paket geliyor ama nabız yok") +
            " (son görüntü $picture ms, son paket $received ms önce, ${heartbeat(ages)}); " +
            "oturumun ${second(nowMs - picture, began)}. saniyesi"
    }
}

/**
 * Ağa duyuru: bu cihazın çekirdeğine bir ARP yayını yaptırmak ("şu adres kimde, bana söyleyin"). Yayın, MAC adresi bilinmeyen
 * bir komşu adrese paket gönderilince çıkar; kök yetkisi, yayın (broadcast) ya da çoklu yayın izni gerekmez, paketin kendisi
 * kimseye ulaşmaz. Adresler burada seçilir; gönderen kod ince ve platforma özgüdür (remoteplay/NetworkNoticeSender).
 */
object NetworkNotice {
    /** Bir duyuruda kaç adrese gönderilir: Wi-Fi yayınları alındısızdır, biri kaybolabilir. */
    const val PER_NOTICE = 2
    /** "discard" kapısı: adres kullanımda çıkarsa bile hiçbir hizmete dokunulmaz. */
    const val PORT = 9
    /** Adresler alt ağın sonundan, en çok bu kadarlık bölümden seçilir. */
    private const val MAX_SPAN = 200L

    /** Duyuru yapılamamasının nedeni; [text] günlüğe yazılır (Mac/iPhone ve Windows'ta aynı). */
    enum class Refusal(val text: String) {
        UNKNOWN_ADDRESS("bu cihazın ağ adresi okunamadı"),
        NOT_HOME("ev ağı adresi değil"),
        POINT_TO_POINT("VPN ya da noktadan noktaya bağlantı"),
        OTHER_SUBNET("PS5 başka bir alt ağda"),
        NO_ROOM("alt ağda uygun adres yok"),
        SEND_FAILED("gönderilemedi"),
    }

    sealed interface Choice {
        data class Targets(val addresses: List<String>) : Choice
        data class Refused(val reason: Refusal) : Choice
    }

    /**
     * Duyurunun gönderileceği adresler. [local] ve [prefix]: bu cihazın konsola giden arayüzü. [avoid]: TV gibi bilinen
     * cihazlar. [round] her duyuruda bir artar: her seferinde başka adresler seçilir (yanıt vermeyen adresi çekirdek bir süre
     * sormaz).
     *
     * Modemler adresleri çoğunlukla baştan dağıttığı için alt ağın son dörtte birinden seçilir. Modemin alışılmış adresleri
     * (.1, .254), ağ ve yayın adresleri (.0, .255), bu cihaz, konsol ve [avoid] hiç seçilmez.
     */
    fun targets(local: String, prefix: Int, pointToPoint: Boolean, console: String, avoid: List<String>, round: Int): Choice {
        val own = parse(local) ?: return Choice.Refused(Refusal.UNKNOWN_ADDRESS)
        val host = parse(console) ?: return Choice.Refused(Refusal.UNKNOWN_ADDRESS)
        if (!isHome(own)) return Choice.Refused(Refusal.NOT_HOME)
        if (pointToPoint) return Choice.Refused(Refusal.POINT_TO_POINT)
        if (prefix !in 8..30) return Choice.Refused(Refusal.NO_ROOM)
        val wild = (1L shl (32 - prefix)) - 1
        if (own or wild != host or wild) return Choice.Refused(Refusal.OTHER_SUBNET)
        val broadcast = own or wild
        val hosts = wild - 1
        val span = minOf(MAX_SPAN, maxOf(hosts / 4, minOf(hosts, 8L)))
        val taken = avoid.mapNotNull(::parse).toSet() + own + host
        val free = (1..span).map { broadcast - it }.filter { it !in taken && (it and 0xff) in 2..253 }
        if (free.isEmpty()) return Choice.Refused(Refusal.NO_ROOM)
        return Choice.Targets((0 until minOf(PER_NOTICE, free.size)).map { text(free[(round * PER_NOTICE + it) % free.size]) })
    }

    private fun parse(address: String): Long? {
        val parts = address.split('.')
        if (parts.size != 4) return null
        var value = 0L
        for (part in parts) {
            if (part.isEmpty() || part.any { it !in '0'..'9' }) return null
            val octet = part.toIntOrNull()?.takeIf { it <= 255 } ?: return null
            value = value shl 8 or octet.toLong()
        }
        return value
    }

    private fun text(address: Long) = "${address shr 24}.${address shr 16 and 0xff}.${address shr 8 and 0xff}.${address and 0xff}"

    /** 10.x, 172.16-31.x, 192.168.x. */
    private fun isHome(address: Long) = address shr 24 == 10L || address shr 20 == 0xac1L || address shr 16 == 0xc0a8L
}
