// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.tv

import com.couchsubs.mobile.tv.samsung.SdbOpen

/** Samsung'da sdb açamayınca ne yapılacağı ([SamsungRemoteRule]). */
enum class SamsungRemoteStep {
    /** TV uygulaması bağlı: hiçbir bağlantı açılmaz, komut gitmez. */
    CONNECTED,
    /** Bu TV sdb ile açılıyor, sdb'ye yalnız o an ulaşılamadı: 8002 denenmez, bekçinin sonraki denemesi beklenir. */
    WAIT,
    /** Uzaktan kumanda bağlantısıyla (8002) açılır; saklı izin yoksa TV izin sorar. */
    REMOTE,
}

/**
 * Samsung'da geliştirici bağlantısı (sdb) TV uygulamasını açamayınca 8002 uzaktan kumanda bağlantısına geçilsin mi.
 *
 * #1862 (CS-YRXPWZ, Android beta.135, Samsung NU7300 Tizen 4.0): Wi-Fi 10 sn kadar gidip geldi; TV yeniden izin sordu ve
 * çalışan TV uygulaması baştan başladı. Bekçi sdb portuna o an ulaşamayınca hemen 8002'ye geçiyordu (günlüğe yazılmıyordu; neden
 * koddan ve olayların zamanından çıkarıldı): TV, uygulama kendiliğinden geri bağlansa da izin soruyor, izin verilince gelen açma
 * komutu çalışan uygulamayı baştan başlatıyordu. Artık:
 * - TV uygulaması (ya da eşleşme bekleyen TV) bağlıysa 8002 hiç açılmaz; TV izin verdikten sonra da yeniden bakılır.
 * - Arka plandaki bekçi, daha önce sdb ile açılmış TV'de sdb'ye yalnız ulaşılamadıysa 8002'ye geçmez, sonraki denemeyi
 *   bekler (sdb izin sormaz; TV adres değiştirdiyse yine ağda aranır). Arka arkaya [MAX_WAITS] denemede de ulaşılamadıysa
 *   kesinti değil, sdb artık çalışmıyor olabilir (Host PC IP değişti, geliştirici modu kapandı): 8002'ye geçilir.
 * - Çeviri başlarken, "Otomatik açmayı dene"de, sdb'nin hiç çalışmadığı TV'de (geliştirici modu kapalı, Host PC IP başka
 *   cihaz) ve TV sdb'de yanıt verip açmadığında 8002 eskisi gibi kullanılır.
 * Windows, Mac ve iPhone'daki SamsungRemoteRule ile aynı; ortak deneme dosyası fixtures/samsung-remote-rule.json.
 */
object SamsungRemoteRule {
    /** Arka plandaki bekçinin 8002'ye geçmeden arka arkaya en çok bu kadar denemesi bekler (30 sn, sonra 1 dk). */
    const val MAX_WAITS = 2

    /**
     * [asked]: açma istendi ([SamsungOpenAsk]); [sdb]: sdb denemesinin sonucu; [sdbKnown]: bu adresteki TV'de sdb daha önce
     * çalıştı; [waits]: arka arkaya beklenen deneme sayısı.
     */
    fun step(connected: Boolean, asked: Boolean, sdb: SdbOpen, sdbKnown: Boolean, waits: Int = 0): SamsungRemoteStep = when {
        connected -> SamsungRemoteStep.CONNECTED
        !asked && sdbKnown && sdb == SdbOpen.UNREACHABLE && waits < MAX_WAITS -> SamsungRemoteStep.WAIT
        else -> SamsungRemoteStep.REMOTE
    }

    // tvinstall.log satırları (dört platformda aynı metin). Jeton ve sertifika yazılmaz; yalnız saklı izin var mı denir.

    fun remoteLine(host: String, sdb: SdbOpen, hasPermission: Boolean): String =
        "Samsung $host: " + (if (sdb == SdbOpen.UNREACHABLE) "geliştirici bağlantısına (sdb) ulaşılamadı"
            else "geliştirici bağlantısı (sdb) uygulamayı açamadı") + "; uzaktan kumanda yolu (8002) deneniyor, " +
            if (hasPermission) "saklı izin var" else "saklı izin yok: TV'de izin penceresi çıkabilir"

    fun waitLine(host: String): String =
        "Samsung $host: geliştirici bağlantısına (sdb) o an ulaşılamadı; bu TV sdb ile açılıyor, uzaktan kumanda yolu (8002) denenmedi, sonraki deneme beklenecek"

    fun connectedLine(host: String): String =
        "Samsung $host: TV uygulaması bu arada bağlandı; uzaktan kumanda yolu (8002) açılmadı"

    fun notSentLine(host: String): String =
        "Samsung $host: 8002 bağlantısı kuruldu ama TV uygulaması bu arada bağlandı; açma komutu gönderilmedi"

    fun sentLine(host: String): String = "Samsung $host: açma komutu 8002'den gönderildi"

    fun noConnectionLine(host: String): String =
        "Samsung $host: 8002 bağlantısı kurulamadı ya da TV'deki izin onaylanmadı; açma komutu gönderilmedi"
}

/**
 * TV uygulamasının açılması istendi mi: çeviri başladı ve uygulama henüz bağlanmadı ya da kullanıcı "Otomatik açmayı dene"
 * dedi. TV uygulaması bağlanınca istek yerine gelmiş sayılır; sonraki denemeler bekçinin kendi denemesidir ve TV'de izin
 * penceresi çıkarmaz ([SamsungRemoteRule]). Windows, Mac ve iPhone'daki SamsungOpenAsk ile aynı.
 */
class SamsungOpenAsk {
    @get:Synchronized var asked = true
        private set
    /** 8002 denenmeden arka arkaya beklenen deneme sayısı. */
    @get:Synchronized var waits = 0
        private set

    /** Kullanıcı açılmasını istedi. */
    @Synchronized fun request() { asked = true; waits = 0 }

    /** TV uygulaması bağlandı. */
    @Synchronized fun connected() { asked = false; waits = 0 }

    /** sdb'ye ulaşılamadı, 8002 denenmedi. */
    @Synchronized fun waited() { waits++ }
}
