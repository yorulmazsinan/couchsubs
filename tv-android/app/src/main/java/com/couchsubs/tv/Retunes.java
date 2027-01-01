// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.tv;

import java.util.Arrays;

/**
 * Uygulama içinde girişin kendiliğinden yeniden açılmasının sınırı: kopan bağlantı (MainActivity.retuneLater) ve görüntü
 * kesintisi (PictureOutage) aynı hakkı kullanır.
 *
 * Kopan bağlantı art arda en çok MAX_ATTEMPTS kez, giderek seyrek denenir; görüntü gelince sayaç baştan başlar. Görüntü gelip
 * hemen yeniden giden TV'de bu sayaç hiç dolmuyor, giriş birkaç saniyede bir sonsuza dek yeniden açılıyordu. Bu yüzden
 * WINDOW_MS içinde en çok WINDOW_MAX kez açılır; hak dolunca giriş seçici gösterilir (PictureOutage.shouldTell). Kullanıcının
 * açtığı giriş (tuş, seçici) ve ekranın öne dönüşü sayılmaz.
 *
 * Android'e bağlı değildir; zaman dışarıdan verilir (bkz. RetunesTest).
 */
final class Retunes {
    static final int MAX_ATTEMPTS = 5;
    static final long STEP_MS = 1_500;
    static final int WINDOW_MAX = 6;
    static final long WINDOW_MS = 120_000;

    private int attempts;
    /** Son açılışların anları, halka; 0'dan küçük: boş. */
    private final long[] opened = new long[WINDOW_MAX];
    private int slot;

    Retunes() { chosen(); }

    /** Girişi kullanıcı (ya da sayfa) seçti: bütün haklar baştan. */
    void chosen() {
        attempts = 0;
        Arrays.fill(opened, -1);
    }

    /** Görüntü geldi: art arda denemeler baştan; WINDOW_MS sınırı sürer. */
    void available() { attempts = 0; }

    /** Kopan bağlantı yeniden denensin mi: kaç ms sonra, -1 ise denenmez. */
    long next(long now) {
        if (attempts >= MAX_ATTEMPTS || !allow(now)) return -1;
        attempts++;
        return STEP_MS * attempts;
    }

    /** Giriş şimdi kendiliğinden yeniden açılabilir mi; true dönerse sayılır. */
    boolean allow(long now) {
        long oldest = opened[slot];
        if (oldest >= 0 && now - oldest < WINDOW_MS) return false;
        opened[slot] = now;
        slot = (slot + 1) % opened.length;
        return true;
    }

    /** Art arda kaçıncı deneme (günlük için). */
    int attempt() { return attempts; }
}
