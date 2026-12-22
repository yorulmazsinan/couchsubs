// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// iPhone uygulaması arka plandan öne dönünce PS5 oturumu yeniden kurulsun mu (#1920, CS-K9DAPN).
///
/// Bildirim Merkezi'ni sonuna dek çekmek, uygulama değiştiriciye kısa bakmak gibi birkaç saniyelik geçişlerde iOS sahneyi
/// arka plana alır ama uygulama askıya alınmadan döner: PS5 akışı sürer (günlükte arka plandayken de PS5 nabzı geliyor).
/// Eskiden her dönüşte sağlam oturum kapatılıp 2 sn sonra yeniden açılıyordu; PS5 eski oturumu ~20-30 sn tuttuğu için
/// yeni istek "Remote is already in use" ile reddediliyor, ekranda "Uzaktan Oynatma başka bir cihazda kullanılıyor"
/// yazıyor, altyazı duruyordu. Kısa geçişte canlı oturuma dokunulmaz; asıl kopma olduysa görüntü bekçisi yine yakalar.
public enum ResumeReconnect {
    /// Bu süreden kısa arka plan geçişinde canlı oturum yeniden kurulmaz.
    public static let shortBackground: TimeInterval = 10

    /// `backgroundSeconds`: arka planda geçen süre (bilinmiyorsa nil). `live`: oturum bağlı ya da bağlanıyor.
    public static func needed(backgroundSeconds: TimeInterval?, live: Bool) -> Bool {
        guard live, let backgroundSeconds else { return true }
        return backgroundSeconds >= shortBackground
    }
}
