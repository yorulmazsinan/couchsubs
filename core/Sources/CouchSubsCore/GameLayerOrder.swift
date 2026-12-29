// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Foundation

/// Oyun penceresinin üstündeki yerinde çeviri katmanının pencere sırası kuralı (#1479, CS-BZR3ZC). Windows'ta aynı kural
/// `GameLayerOrder` (CouchSubs.Shell); ortak vakalar Fixtures/game-layer.json.
///
/// Katman eskiden hiç "her zaman üstte" değildi, yalnız oyun penceresinin hemen üstüne konuyordu; oyun penceresi her öne
/// alınışında bir sonraki yoklamaya kadar katmanı örtüyordu, "her zaman üstte" bir oyun penceresinin ise hep altında
/// kalıyordu. Artık oyun penceresi ön plandayken katman da her zaman üsttedir. Öne başka bir pencere gelince bu kalkar ve
/// katman yine oyun penceresinin hemen üstünde, öndeki pencerenin arkasında durur.
public enum GameLayerOrder {
    /// Ön plandaki pencere okunan oyun penceresine göre ne: kendisi, aynı programın başka penceresi, başka program.
    public enum Foreground: String, Decodable, Sendable { case unknown, game, program, other }

    /// Aynı programın öndeki penceresi oyunun en az bu kadarını kaplıyorsa onu örtüyor sayılır (tam ekran penceresinin ince
    /// araç çubuğu sayılmaz).
    public static let coverShare: CGFloat = 0.06

    /// Katman her zaman üstte mi: oyun penceresi ya da aynı programın onu örtmeyen bir penceresi ön plandayken evet. Ön plan
    /// bilinmiyorsa önceki durum sürer.
    public static func front(_ foreground: Foreground, covers: Bool, previous: Bool) -> Bool {
        switch foreground {
        case .unknown: previous
        case .game: true
        case .program: !covers
        case .other: false
        }
    }

    /// Öbür pencere oyun penceresinin en az `coverShare` kadarının üstüne geliyor mu.
    public static func covers(game: CGRect, other: CGRect) -> Bool {
        guard game.width > 0, game.height > 0 else { return false }
        let shared = game.intersection(other)
        guard !shared.isNull, shared.width > 0, shared.height > 0 else { return false }
        return shared.width * shared.height >= coverShare * game.width * game.height
    }

    /// Katmanın pencere numarası (`NSWindow.windowNumber`). Pencere ilk kez gösterilene dek numarası yoktur, AppKit -1 verir:
    /// `CGWindowID(-1)` uygulamayı çökertiyordu, yani oyunun üstünde çizilecek ilk öğede (#1989). Yalnız Mac.
    public static func windowID(_ number: Int) -> UInt32? { number > 0 ? UInt32(exactly: number) : nil }

    /// Katman yeniden öne alınmalı mı; numarası yoksa (henüz gösterilmedi) her zaman. Her zaman üstteyken (`front`) oyun
    /// penceresinin önünde bir yerde olması yeter, değilken hemen önünde durmalı. `above`: oyun penceresinin önündeki
    /// pencereler, önden arkaya. Yalnız Mac.
    public static func needsOrder(front: Bool, layer: UInt32?, above: [UInt32]) -> Bool {
        guard let layer else { return true }
        return front ? !above.contains(layer) : above.last != layer
    }

    /// Katmanın penceresi ile oyun penceresinin kenarları arasındaki en büyük fark (yuvarlama).
    public static let placeTolerance: CGFloat = 4

    /// Katmanın penceresi oyun penceresinin tam üstünde mi.
    public static func inPlace(layer: CGRect, target: CGRect) -> Bool {
        abs(layer.minX - target.minX) <= placeTolerance && abs(layer.minY - target.minY) <= placeTolerance
            && abs(layer.maxX - target.maxX) <= placeTolerance && abs(layer.maxY - target.maxY) <= placeTolerance
    }
}

/// Katmanın bir yoklamadaki durumu, günlük için. Pencere başlığı ya da program adı yazılmaz.
public struct GameLayerState: Equatable, Sendable {
    /// Katman neden görünmüyor; görünüyorsa `none`.
    public enum Reason: String, Decodable, Sendable {
        case none, settingOff, notOnComputer, noFrame, closed, hidden, minimized, otherDesktop, shape, nothing
    }

    public var reason = Reason.none
    public var items = 0
    public var foreground = GameLayerOrder.Foreground.unknown
    public var gameFullScreen = false
    public var gameTopmost = false
    public var layerTopmost = false
    public var layerAbove = false
    /// Katmanın penceresinin gerçek yeri ve olması gereken yer (ekran koordinatı, sol üst başlangıç).
    public var layer: CGRect?
    public var target: CGRect?
    /// Okunan karenin ve pencerenin boyu; yalnız `shape` için.
    public var frame = CGSize.zero
    public var window = CGSize.zero

    public init(reason: Reason = .none) { self.reason = reason }

    public var line: String {
        let name = "oyun penceresi katmanı: "
        if reason == .nothing { return name + "gizli (çizilecek öğe yok)" }
        if let why { return "\(name)kapalı (\(why))" }
        let game = [gameFullScreen ? "tam ekran" : nil, gameTopmost ? "her zaman üstte" : nil].compactMap { $0 }.joined(separator: ", ")
        return "\(name)açık, \(items) öğe; \(front)" + (game.isEmpty ? "" : "; oyun penceresi \(game)")
            + "; katman oyunun \(layerAbove ? "üstünde" : "ALTINDA")\(layerTopmost ? ", her zaman üstte" : "")" + place
    }

    private var place: String {
        guard let layer, let target else { return "" }
        return GameLayerOrder.inPlace(layer: layer, target: target) ? "; yeri \(Self.text(layer))"
            : "; katman YERİNDE DEĞİL: \(Self.text(layer)), hedef \(Self.text(target))"
    }

    /// Boy ve sol üst köşe: "1920x1080 (0,0)".
    private static func text(_ rect: CGRect) -> String {
        "\(Int(rect.width))x\(Int(rect.height)) (\(Int(rect.minX)),\(Int(rect.minY)))"
    }

    private var front: String {
        switch foreground {
        case .game: "oyun penceresi ön planda"
        case .program: "programın başka penceresi ön planda"
        case .other: "başka pencere ön planda"
        case .unknown: "ön plan bilinmiyor"
        }
    }

    private var why: String? {
        switch reason {
        case .none, .nothing: nil
        case .settingOff: "ayar kapalı"
        case .notOnComputer: "altyazı bilgisayar ekranında değil"
        case .noFrame: "pencereden kare gelmedi"
        case .closed: "pencere kapandı"
        case .hidden: "pencere görünmüyor"
        case .minimized: "pencere küçültülmüş"
        case .otherDesktop: "pencere başka masaüstünde"
        case .shape: "kare oranı uymuyor: kare \(Int(frame.width))x\(Int(frame.height)), pencere \(Int(window.width))x\(Int(window.height))"
        }
    }
}

/// Katmanın durumunu günlüğe seyrelterek verir: yalnız değişince (öğe sayısının değişmesi sayılmaz) ve en çok
/// `minIntervalMs` arayla. Arada değişen durum, süre dolunca hâlâ farklıysa yazılır.
public struct GameLayerLog {
    public static let minIntervalMs = 5000

    private var last: GameLayerState?
    private var lastAt = 0

    public init() {}

    /// Yazılacak satır; yazılmayacaksa nil.
    public mutating func next(_ state: GameLayerState, now: Int) -> String? {
        var key = state
        key.items = 0
        guard key != last, last == nil || now - lastAt >= Self.minIntervalMs else { return nil }
        last = key
        lastAt = now
        return state.line
    }

    /// Yeni oturum: ilk durum yeniden yazılır.
    public mutating func reset() { last = nil }
}
