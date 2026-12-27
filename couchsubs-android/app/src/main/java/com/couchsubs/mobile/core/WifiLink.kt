// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.core

import android.content.Context
import android.net.wifi.WifiManager

/**
 * Bu telefonun Wi-Fi bağlantısının günlük satırı: "Wi-Fi: 2,4 GHz (kanal 1), sinyal -43 dBm, 144 Mbps".
 *
 * CS-FP6D4M: telefonun Wi-Fi'ı görüntü akarken 1-2 dakikada bir kopuyordu; sinyali çok iyiydi ama 2,4 GHz ağındaydı. Bant
 * günlükte yalnız Xbox oturumunda (WebRTC'nin kendi satırlarında) göründüğü için önce "modeme yaklaşın" denmişti. Mac
 * `WifiLink.swift` ve Windows `WifiLink.cs` aynı biçimi yazar.
 */
object WifiLink {
    fun line(ghz: String, channel: Int?, signal: String?, mbps: Int?): String = listOfNotNull(
        "Wi-Fi: $ghz GHz" + (channel?.let { " (kanal $it)" } ?: ""),
        signal?.let { "sinyal $it" },
        mbps?.takeIf { it > 0 }?.let { "$it Mbps" },
    ).joinToString(", ")

    /** Frekanstan (MHz) bant ve kanal; Wi-Fi frekansı değilse null. */
    fun band(mhz: Int): Pair<String, Int>? = when (mhz) {
        2484 -> "2,4" to 14
        in 2412..2472 -> "2,4" to (mhz - 2407) / 5
        in 5160..5885 -> "5" to (mhz - 5000) / 5
        in 5955..7115 -> "6" to (mhz - 5950) / 5
        else -> null
    }

    /** Telefonun şu anki Wi-Fi bağlantısı; Wi-Fi'da değilse ya da okunamazsa null. Ağın adı okunmaz ve yazılmaz. */
    @Suppress("DEPRECATION")
    fun read(context: Context): String? = runCatching {
        val info = (context.applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager).connectionInfo ?: return null
        val (ghz, channel) = band(info.frequency) ?: return null
        line(ghz, channel, info.rssi.takeIf { it in -126..0 }?.let { "$it dBm" }, info.linkSpeed)
    }.getOrNull()
}
