// SPDX-License-Identifier: AGPL-3.0-only
import Foundation

/// Telefon ekranının açık kalması: çeviri sürerken ve TV'ye uygulama kurulurken. İkisi birlikte sürebilir; kurulumun bitmesi
/// çevirinin ekranını kapatmaz (iOS kilitlenen uygulamayı askıya alır, çeviri dururdu).
public struct ScreenAwake: Equatable, Sendable {
    private var translating = false
    private var installs = 0

    public init() {}

    public var isOn: Bool { translating || installs > 0 }

    public mutating func translation(_ running: Bool) { translating = running }
    public mutating func installStarted() { installs += 1 }
    public mutating func installEnded() { installs = max(0, installs - 1) }
}
