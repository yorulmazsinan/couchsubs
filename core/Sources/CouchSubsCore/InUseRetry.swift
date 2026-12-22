// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// PS5 "Remote Play already in use" dediğinde ekranda ne yazılacağı (#1920; Windows ve Android'deki InUseRetry ile aynı kural).
///
/// Uygulama inUse kopmasında kendiliğinden yeniden dener (8, 16, 32 sn). Çoğu zaman reddin nedeni bizim kendi eski
/// oturumumuzdur: PS5 onu birkaç saniye daha açık tutar. Eskiden ilk denemeden itibaren "Uzaktan Oynatma başka bir cihazda
/// kullanılıyor" yazıyordu; kullanıcı bunu görüp çeviriyi durduruyordu (CS-K9DAPN). İlk `releasingTries` inUse
/// kopmasında "PS5 önceki bağlantıyı kapatıyor" denir; ardı ardına daha çok inUse gelirse gerçekten başka bir cihaz
/// bağlıdır, eski açıklayıcı metin görünür. Akış kurulunca ya da başka nedenli bir kopma gelince sayım baştan başlar.
public struct InUseRetry: Equatable, Sendable {
    /// Bu kadar inUse kopmasına dek "önceki bağlantı kapanıyor" denir (bekleme 8 + 16 + 32 sn ≈ 1 dk).
    public static let releasingTries = 3

    public enum Event: Equatable, Sendable {
        case connecting, streaming, inUse, otherDisconnect
    }

    /// Akıştan ya da başka nedenli kopmadan beri ardı ardına gelen inUse kopması sayısı.
    public private(set) var count = 0

    public init() {}

    public mutating func reset() { count = 0 }

    public mutating func note(_ event: Event) {
        switch event {
        case .connecting: break
        case .streaming, .otherDisconnect: count = 0
        case .inUse: count += 1
        }
    }

    /// inUse yeniden denemesi sürüyor ve büyük olasılıkla PS5 kendi eski oturumumuzu kapatıyor.
    public var releasing: Bool { count >= 1 && count <= Self.releasingTries }
}
