// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.service

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** TV uygulaması 30 saniyede bağlanmayınca ve deneme yazısı TV'ye gitmeyince gösterilen notlar (iPhone ile aynı). */
class TvWaitNoteTest {
    @Test
    fun noteAppearsOnlyWhileNoTvIsConnected() {
        val running = LiveStatus(running = true)
        assertTrue(running.afterTvWait(targetsTv = true).tvWaitingLong)
        assertFalse(running.afterTvWait(targetsTv = false).tvWaitingLong)
        assertFalse(running.withTvs(1).afterTvWait(targetsTv = true).tvWaitingLong)
        assertFalse(running.copy(demo = true).afterTvWait(targetsTv = true).tvWaitingLong)
        assertFalse(LiveStatus().afterTvWait(targetsTv = true).tvWaitingLong)
    }

    @Test
    fun connectedTvClearsTheNotes() {
        val waiting = LiveStatus(running = true, tvWaitingLong = true, testTvNotConnected = true, tvReconnecting = true)
        val connected = waiting.withTvs(1)
        assertEquals(1, connected.connectedTvs)
        assertFalse(connected.tvWaitingLong)
        assertFalse(connected.testTvNotConnected)
        assertFalse(connected.tvReconnecting)
        // Bağlantı kopunca notlar kendiliğinden geri gelmez; sayı sıfırlanır.
        assertEquals(LiveStatus(running = true), connected.withTvs(0))
        assertTrue(waiting.withTvs(0).testTvNotConnected)
    }
}
