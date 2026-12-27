// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class WifiLinkTest {
    @Test
    fun line() {
        assertEquals("Wi-Fi: 2,4 GHz (kanal 1), sinyal -43 dBm, 144 Mbps", WifiLink.line("2,4", 1, "-43 dBm", 144))
        assertEquals("Wi-Fi: 5 GHz", WifiLink.line("5", null, null, 0))
    }

    @Test
    fun bandComesFromTheFrequency() {
        assertEquals("2,4" to 1, WifiLink.band(2412))
        assertEquals("2,4" to 9, WifiLink.band(2452))
        assertEquals("2,4" to 14, WifiLink.band(2484))
        assertEquals("5" to 36, WifiLink.band(5180))
        assertEquals("5" to 44, WifiLink.band(5220))
        assertEquals("6" to 1, WifiLink.band(5955))
        assertNull(WifiLink.band(-1))
        assertNull(WifiLink.band(0))
    }
}
