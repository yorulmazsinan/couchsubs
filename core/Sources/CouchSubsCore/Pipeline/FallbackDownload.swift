// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Çevrimiçi motorun (DeepL, yapay zekâ, yerel model) yedeği olan ücretsiz çevirinin dil paketi eksik mi. Çevrimiçi motor
/// seçiliyken paket baştan istenmez: yedeğe hiç düşmeyen kullanıcıya uyarı gerekmez. Bir satır yedeğe düşüp paket olmadığı
/// için çevrilemeyince (`needed`) "İndir" kartı çıkar ve paket inene dek kalır. Eskiden ana ekrana dönünce ya da çeviri
/// yeniden başlayınca durum "hazır"a çekiliyordu; Gemini'nin sınırı dolu, paket inmemişken hiçbir satır çevrilmiyor, uygulama
/// sorunsuz görünüyordu (GitHub #1977). Android: `FreeModelState`.
public struct FallbackDownload: Equatable, Sendable {
    /// Yedek gerekti ama dil paketi yoktu. Uygulama yeniden açılınca da geçerlidir (`StoreKey.fallbackDownload`).
    public private(set) var needed: Bool

    public init(needed: Bool = false) { self.needed = needed }

    /// Bir çevirinin sonucu (altyazı satırı, ekran ya da bölge çevirisi).
    public mutating func lineResult(_ error: TranslatorError?, onlineActive: Bool) {
        if onlineActive, error == .needsDownload { needed = true }
    }

    /// Paketin sistemdeki durumuna (`local`) göre gösterilecek durum: ücretsiz motorda paketin kendi durumu; çevrimiçi motorda
    /// yalnız yedek gerektiyse ve paket hâlâ yoksa `needsDownload`. Paket indiyse uyarı biter.
    public mutating func status(local: TranslatorStatus, onlineActive: Bool) -> TranslatorStatus {
        guard onlineActive else { return local }
        if local != .needsDownload { needed = false }
        return needed ? .needsDownload : .ready
    }
}
