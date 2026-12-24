// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation

/// Bilgisayardaki altyazı penceresi hangi ekranda dursun (#1909: OBS projektörü ikinci monitörde okunurken altyazı dizüstünün
/// ana ekranında açılmıştı, kullanıcı "altyazı gelmiyor" sandı). Windows'ta aynı kural `OverlayPlacement.ChooseScreen`; ortak
/// vakalar Fixtures/overlay-screen.json. Yalnız Mac kullanır: iPhone'da altyazı penceresi yoktur.
public struct OverlayScreenChoice: Equatable, Sendable {
    /// Pencere neden o ekranda.
    public enum Reason: Sendable {
        case primary, gameWindow, saved
    }

    public let reason: Reason
    /// Ekranın kimliği (CGDirectDisplayID); yalnız `gameWindow`'da dolu.
    public let display: UInt32?

    public init(reason: Reason, display: UInt32? = nil) {
        self.reason = reason
        self.display = display
    }

    public static let primary = OverlayScreenChoice(reason: .primary)

    /// Okunan oyun penceresinin ekranı en çok bu sıklıkla yoklanır.
    public static let checkInterval: TimeInterval = 1

    /// Kayıtlı yer her zaman önce gelir. Kayıt yoksa ve görüntü bir pencereden okunuyorsa o pencerenin en çok bulunduğu ekran;
    /// pencerenin yeri o an okunamıyorsa (küçültüldü, kapandı, başka masaüstünde) çeviri sürerken son bilinen ekran, hiç
    /// bilinmiyorsa ana ekran. Ekran aynı kaldıkça karar da aynıdır: altyazı penceresi yalnız karar değişince yeniden yerleşir.
    /// - Parameters:
    ///   - window: Okunan pencerenin çerçevesi, `displays` ile aynı düzlemde.
    ///   - previous: Bu çevirideki son karar; çeviri yeni başladıysa `.primary`.
    public static func choose(saved: Bool, readsWindow: Bool, window: CGRect?, displays: [OverlayFrameMemory.Display],
                              previous: OverlayScreenChoice) -> OverlayScreenChoice {
        if saved { return OverlayScreenChoice(reason: .saved) }
        guard readsWindow else { return .primary }
        if let window, let display = OverlayFrameMemory.display(under: window, displays: displays) {
            return OverlayScreenChoice(reason: .gameWindow, display: display.id)
        }
        return previous.reason == .gameWindow && displays.contains { $0.id == previous.display } ? previous : .primary
    }

    /// Kayıtlı yer yokken pencerenin yeri: ekranın çalışma alanının (menü çubuğu ve Dock dışı) altında ortada, %70 genişlikte.
    /// macOS'un ekran düzleminde (y yukarı doğru artar): alttan boşluk `minY`'den ölçülür.
    public static func defaultFrame(workArea: CGRect, height: CGFloat) -> CGRect {
        let width = max(OverlayFrameMemory.smallestWidth, (workArea.width * 0.7).rounded())
        return CGRect(x: workArea.midX - width / 2, y: workArea.minY + workArea.height * 0.04, width: width, height: height)
    }

    /// Kararın günlük satırı: ekranın sırası (1'den; bilinmiyorsa 0), boyu ve neden. Pencere başlığı ya da monitör adı yazılmaz
    /// (kişisel olabilir).
    public static func log(number: Int, size: CGSize, reason: Reason) -> String {
        let why = switch reason {
        case .gameWindow: "oyun penceresi"
        case .saved: "kayıtlı yer"
        case .primary: "ana ekran"
        }
        let screen = number > 0 ? "\(number). ekran" : "ekran"
        return "altyazı penceresi: \(screen) (\(Int(size.width.rounded()))x\(Int(size.height.rounded()))), neden: \(why)"
    }
}
