// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.remoteplay

import com.couchsubs.mobile.core.ConsoleSilence
import com.couchsubs.mobile.core.NetworkNotice
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.net.DatagramSocket
import java.net.InetAddress

/** Ağa duyurunun gönderilmesi ve yerel katmandan gelen süreler (#1862); kurallar `ConsoleSilenceTest`'te. */
class NetworkNoticeSenderTest {
    /** Ev ağı olmayan yola (burada loopback) hiçbir şey gönderilmez; nedeni döner. */
    @Test fun nothingIsSentOutsideTheHomeNetwork() {
        assertEquals(NetworkNotice.Refusal.NOT_HOME.text, NetworkNoticeSender().send("127.0.0.1", emptyList()))
    }

    /** Gerçek gönderim: yalnız CI makinesinde (geliştiricinin ağına paket gitmesin). Konsol yerine aynı alt ağdaki komşu adres. */
    @Test fun noticeIsSentFromARealInterface() {
        assumeTrue(System.getenv("CI") != null)
        val local = DatagramSocket().use { it.connect(InetAddress.getByName("1.1.1.1"), 9); it.localAddress.hostAddress!! }
        val octets = local.split('.').map(String::toInt).toMutableList()
        assumeTrue(octets.size == 4 && octets[0] in listOf(10, 172, 192))
        octets[3] = if (octets[3] > 2) octets[3] - 1 else octets[3] + 1
        val sender = NetworkNoticeSender()
        assertNull(sender.send(octets.joinToString("."), emptyList()))
        assertNull(sender.send(octets.joinToString("."), emptyList()))
    }

    /** Üst 32 bit son paket, alt 32 bit son nabız; 0xffffffff "henüz gelmedi" (couchsubs-jni.c sessionSilence). */
    @Test fun packedAgesAreUnpacked() {
        assertEquals(ConsoleSilence.Ages(12, 3400, 50), NativeBridge.silenceAges(12L shl 32 or 3400, 50))
        assertEquals(ConsoleSilence.Ages(12, null, null), NativeBridge.silenceAges(12L shl 32 or 0xffffffffL, null))
        assertEquals(ConsoleSilence.Ages(null, null, null), NativeBridge.silenceAges(-1L, null))
    }
}
