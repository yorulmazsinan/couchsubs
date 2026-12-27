// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.ui

import android.app.Application
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.click
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.unit.dp
import com.couchsubs.mobile.core.PhoneSubtitleLayout
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** Altyazı ekranının üst satırı (#1970): görüntü gelirken gizlenir, dokununca geri gelir; bağlantı yokken hep görünür. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = Application::class)
class SubtitleControlsTest {
    @get:Rule val compose = createAndroidComposeRule<androidx.activity.ComponentActivity>()
    private var live by mutableStateOf(true)
    private var pressed = 0

    private fun show() {
        compose.mainClock.autoAdvance = false
        compose.setContent {
            var touches by remember { mutableIntStateOf(0) }
            Box(Modifier.fillMaxSize().testTag("ekran").onAnyTouch { touches++ }) {
                SubtitleControls(live, touches) { Box(Modifier.size(80.dp).testTag("dugme").clickable { pressed++ }) }
            }
        }
        pass(100)
    }

    /** Sahte saat küçük adımlarla ilerler; her adımda durum değişiklikleri (anlık görüntü bildirimleri) işlenir. */
    private fun pass(ms: Long) {
        var left = ms
        while (left > 0) {
            compose.mainClock.advanceTimeBy(minOf(left, 100L))
            compose.waitForIdle()
            left -= 100
        }
    }

    private fun connect(value: Boolean) = compose.runOnUiThread { live = value }

    private fun touch(at: Offset) {
        compose.onNodeWithTag("ekran").performTouchInput { click(at) }
        pass(600)
    }

    @Test fun hidesAfterAWhileAndComesBackOnTouch() {
        show()
        compose.onNodeWithTag("dugme").assertExists()
        pass(PhoneSubtitleLayout.CONTROLS_HIDE_AFTER_MS + 1_000)
        compose.onNodeWithTag("dugme").assertDoesNotExist()
        // Gizliyken düğmenin yerine dokunmak yalnız gösterir, düğmeye basmaz; görünürken basar.
        touch(Offset(10f, 10f))
        compose.onNodeWithTag("dugme").assertExists()
        assertEquals(0, pressed)
        touch(Offset(10f, 10f))
        assertEquals(1, pressed)
        pass(PhoneSubtitleLayout.CONTROLS_HIDE_AFTER_MS + 1_000)
        compose.onNodeWithTag("dugme").assertDoesNotExist()
    }

    @Test fun touchRestartsTheWait() {
        show()
        pass(3_000)
        touch(Offset(200f, 200f))
        pass(2_500)
        compose.onNodeWithTag("dugme").assertExists()
    }

    @Test fun staysWhileNotConnected() {
        live = false
        show()
        pass(20_000)
        compose.onNodeWithTag("dugme").assertExists()
        connect(true)
        pass(PhoneSubtitleLayout.CONTROLS_HIDE_AFTER_MS + 1_000)
        compose.onNodeWithTag("dugme").assertDoesNotExist()
        connect(false)
        pass(1_000)
        compose.onNodeWithTag("dugme").assertExists()
    }
}
