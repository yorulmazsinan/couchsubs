// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.tv;

/**
 * Katman modunda TV'nin girişinin ne zaman değiştirileceği: katman açılınca, kullanıcı giriş seçince ve CouchSubs yeni
 * adresle yeniden açılınca.
 *
 * Katman açıkken sistem süreci öldürürse servis kendiliğinden yeniden başlar (START_STICKY, 0.9.141) ve sayfa girişi yeniden
 * açmak ister. Kullanıcı bir şey istememiştir, TV'de o sırada başka giriş ya da uygulama açık olabilir: TV'nin girişi
 * değiştirilmez, yalnız hatırlanır.
 *
 * Android'e bağlı değildir (bkz. OverlayInputTest).
 */
final class OverlayInput {
    /** TV'nin en son geçirildiği giriş (0: henüz geçilmedi). */
    private int opened;
    /** Servis kendiliğinden yeniden başladı; sayfanın ilk isteği TV'nin girişini değiştirmez. */
    private boolean keep;

    void restarted() { keep = true; }

    /** CouchSubs yeni adresle yeniden açıldı: TV başka uygulamaya geçmiş olabilir, giriş yeniden açılır. */
    void relaunched() {
        keep = false;
        opened = 0;
    }

    /** Sayfa bu girişi istiyor: TV'nin girişi değiştirilsin mi. */
    boolean wants(int port) {
        if (keep) {
            keep = false;
            opened = port;
            return false;
        }
        return port != opened;
    }

    void opened(int port) { opened = port; }
}
