// SPDX-License-Identifier: AGPL-3.0-only

/// Bu cihazın Wi-Fi bağlantısının günlük satırı: "Wi-Fi: 2,4 GHz (kanal 1), sinyal -43 dBm, 144 Mbps".
///
/// CS-FP6D4M: telefonun Wi-Fi'ı görüntü akarken 1-2 dakikada bir kopuyordu; sinyali çok iyiydi ama 2,4 GHz ağındaydı. Bant
/// günlükte yalnız Xbox oturumunda (WebRTC'nin kendi satırlarında) göründüğü için önce "modeme yaklaşın" denmişti. Android
/// `WifiLink.kt` ve Windows `WifiLink.cs` aynı biçimi yazar; iPhone bandı uygulamalara vermez.
public enum WifiLink {
    public static func line(ghz: String, channel: Int?, signal: String?, mbps: Int?) -> String {
        var parts = ["Wi-Fi: \(ghz) GHz" + (channel.map { " (kanal \($0))" } ?? "")]
        if let signal { parts.append("sinyal \(signal)") }
        if let mbps, mbps > 0 { parts.append("\(mbps) Mbps") }
        return parts.joined(separator: ", ")
    }
}
