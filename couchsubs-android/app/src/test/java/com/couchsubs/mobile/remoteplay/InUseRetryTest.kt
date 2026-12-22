// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.remoteplay

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * PS5 "already in use" yeniden denemesinde durum metni (#1920). Ortak deneme dosyası fixtures/inuse-retry.json
 * (core/Tests/CouchSubsCoreTests/Fixtures kopyası; Mac/iPhone ve Windows `InUseRetryTests` aynı dosyayı okur).
 */
class InUseRetryTest {
    private fun fixture(): JSONObject {
        val stream = javaClass.classLoader!!.getResourceAsStream("fixtures/inuse-retry.json")!!
        return JSONObject(stream.bufferedReader().use { it.readText() })
    }

    private fun event(name: String) = when (name) {
        "connecting" -> InUseRetry.Event.CONNECTING
        "streaming" -> InUseRetry.Event.STREAMING
        "inUse" -> InUseRetry.Event.IN_USE
        else -> InUseRetry.Event.OTHER_DISCONNECT
    }

    @Test fun fixtureCases() {
        val fixture = fixture()
        assertEquals(InUseRetry.RELEASING_TRIES, fixture.getInt("releasingTries"))
        val cases = fixture.getJSONArray("cases")
        assertTrue(cases.length() > 0)
        for (i in 0 until cases.length()) {
            val item = cases.getJSONObject(i)
            val events = item.getJSONArray("events")
            val releasing = item.getJSONArray("releasing")
            assertEquals(events.length(), releasing.length())
            val retry = InUseRetry()
            for (j in 0 until events.length()) {
                retry.note(event(events.getString(j)))
                assertEquals("${item.getString("name")} #$j ${events.getString(j)}", releasing.getBoolean(j), retry.releasing)
            }
        }
    }

    @Test fun eventOfSessionState() {
        assertEquals(InUseRetry.Event.IN_USE, InUseRetry.eventOf(SessionState.Disconnected(DisconnectKind.IN_USE)))
        assertEquals(InUseRetry.Event.OTHER_DISCONNECT, InUseRetry.eventOf(SessionState.Disconnected(DisconnectKind.NETWORK)))
        assertEquals(InUseRetry.Event.CONNECTING, InUseRetry.eventOf(SessionState.Connecting))
        assertEquals(InUseRetry.Event.STREAMING, InUseRetry.eventOf(SessionState.Streaming))
    }

    @Test fun resetForgetsTheCount() {
        val retry = InUseRetry()
        repeat(5) { retry.note(InUseRetry.Event.IN_USE) }
        assertFalse(retry.releasing)
        retry.reset()
        retry.note(InUseRetry.Event.IN_USE)
        assertTrue(retry.releasing)
    }
}
