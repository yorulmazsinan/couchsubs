// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.tv;

import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import org.junit.Test;

/** Katmanın TV'nin girişini ne zaman değiştirdiği (bkz. OverlayInput). */
public class OverlayInputTest {
    @Test
    public void openingTheOverlaySwitchesTheTvOnce() {
        OverlayInput input = new OverlayInput();
        assertTrue(input.wants(2));
        input.opened(2);
        assertFalse(input.wants(2));
        assertTrue(input.wants(3));
        // CouchSubs yeni adresle yeniden açıldı: TV başka uygulamaya geçmiş olabilir.
        input.relaunched();
        assertTrue(input.wants(2));
    }

    /** Sistem öldürülen katmanı geri getirdi: kullanıcının TV'de açtığı giriş değişmez; sonradan istenen giriş açılır. */
    @Test
    public void overlayRestartedByTheSystemLeavesTheTvOnItsInput() {
        OverlayInput input = new OverlayInput();
        input.restarted();
        assertFalse(input.wants(1));
        assertFalse(input.wants(1));
        assertTrue(input.wants(3));
        input.opened(3);
        assertFalse(input.wants(3));
    }

    @Test
    public void relaunchAfterARestartSwitchesAgain() {
        OverlayInput input = new OverlayInput();
        input.restarted();
        input.relaunched();
        assertTrue(input.wants(1));
    }
}
