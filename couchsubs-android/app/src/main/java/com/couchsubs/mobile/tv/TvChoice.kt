// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.tv

/**
 * Altyazı hedefi ekranında TV seçimi (iPhone TargetScreen ile aynı kural): ağda bulunan ya da elle yazılan TV seçilince
 * çeviride açılacak ve önde tutulacak TV o olur ([InstalledTv]; TvSessionLauncher onu kullanır). Eskiden Android'de TV'ler
 * yalnız listeleniyordu; TV uygulaması bu telefondan kurulmadıysa TV hiç açılmıyordu.
 */
object TvChoice {
    /** Seçilen TV; aynı TV yeniden seçildiyse bilinen ADB kapısı ve TV uygulaması sürümü korunur. */
    /** TV'nin kimliği (uuid/mac) biliniyorsa kayda yazılır; adres değişince TV bununla bulunur. */
    fun select(current: InstalledTv?, tv: FoundTv): InstalledTv =
        if (current != null && current.brand == tv.brand && current.host == tv.host)
            current.copy(uuid = current.uuid ?: TvIdentity.normalizedUuid(tv.uuid), mac = current.mac ?: TvIdentity.normalizedMac(tv.mac))
                .takeIf { it != current } ?: current
        else InstalledTv(tv.brand, tv.host, uuid = TvIdentity.normalizedUuid(tv.uuid), mac = TvIdentity.normalizedMac(tv.mac))

    /**
     * Adresi bilinmeyen Android TV seçildi (elle ya da TV'nin Play Store'undan kuruldu: "TV'de kurdum, devam"): kayıtlı Android
     * TV korunur; başka markanın kaydı bırakılır (yoksa çeviride eski TV açılıyordu). TV uygulaması telefonu kendisi bulur,
     * onaylanınca kayıt [PairedTv.shouldAdopt] ile tamamlanır (iPhone `PairedTV.storeInstallRecord` ile aynı kural).
     */
    fun withoutAddress(current: InstalledTv?): InstalledTv? = current?.takeIf { it.brand == TvBrand.ANDROID_TV }

    /** TV seçildi ama TV uygulaması henüz eşleşmedi, adresi yok: ana ekran "TV bekleniyor" der (iPhone ile aynı). */
    fun awaitsTv(current: InstalledTv?, name: String?): Boolean = current == null && name != null

    /** Gösterilecek liste: kayıtlı TV ağda görünmüyorsa (kapalı olabilir) yine en üstte durur. */
    fun list(found: List<FoundTv>, current: InstalledTv?, currentName: String?): List<FoundTv> {
        if (current == null || found.any { it.brand == current.brand && it.host == current.host }) return found
        return listOf(FoundTv(currentName ?: current.host, current.host, current.brand)) + found
    }

    fun isSelected(tv: FoundTv, current: InstalledTv?): Boolean = current?.brand == tv.brand && current.host == tv.host
}
