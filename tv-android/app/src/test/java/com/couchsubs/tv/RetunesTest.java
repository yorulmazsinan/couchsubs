// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.tv;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import org.junit.Test;

/** Girişin kendiliğinden yeniden açılması (bkz. Retunes). */
public class RetunesTest {
    @Test
    public void lostConnectionIsRetriedFiveTimesMoreAndMoreRarely() {
        Retunes retunes = new Retunes();
        long now = 0;
        for (int i = 1; i <= Retunes.MAX_ATTEMPTS; i++) {
            long delay = retunes.next(now);
            assertEquals(1_500L * i, delay);
            assertEquals(i, retunes.attempt());
            now += delay;
        }
        assertEquals(-1, retunes.next(now));
    }

    /**
     * Görüntü her açılıştan hemen sonra gelip gidiyor (TV girişi uygulamada tutmuyor): görüntü gelişi sayacı sıfırladığından
     * giriş birkaç saniyede bir sonsuza dek yeniden açılıyordu.
     */
    @Test
    public void pictureThatComesAndGoesDoesNotReopenTheInputForever() {
        Retunes retunes = new Retunes();
        int opened = 0;
        for (long now = 0; now < Retunes.WINDOW_MS; now += 3_000) {
            if (retunes.next(now) >= 0) opened++;
            retunes.available();
        }
        assertEquals(Retunes.WINDOW_MAX, opened);
        assertFalse(retunes.allow(Retunes.WINDOW_MS - 1));
        // Kullanıcı girişi yeniden seçti: hak baştan başlar.
        retunes.chosen();
        assertTrue(retunes.next(Retunes.WINDOW_MS - 1) >= 0);
    }

    /** Uzun oturumda arada bir kopan bağlantı (konsol çözünürlük değiştirdi) her seferinde yeniden açılır. */
    @Test
    public void occasionalLossIsAlwaysRetried() {
        Retunes retunes = new Retunes();
        for (long now = 0; now < 3_600_000; now += 60_000) {
            assertTrue(retunes.next(now) >= 0);
            retunes.available();
            assertTrue(retunes.allow(now + 30_000));
        }
    }
}
