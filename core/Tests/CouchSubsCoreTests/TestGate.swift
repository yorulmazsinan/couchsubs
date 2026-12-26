// SPDX-License-Identifier: AGPL-3.0-only
import Foundation

/// Deneme çevirmenlerinin beklediği kapı: kapalıyken `wait` bekler, `open` bekleyenlerin hepsini bırakır. Çevirmen ana iş
/// parçacığının dışında çalışır; "kapalı mı" diye bakıp beklemeye yazılması arasında kapı açılırsa eskiden kimse onu
/// uyandırmıyordu, test (ve CI) sonsuza kadar bekliyordu. Bakmak ile yazılmak burada tek kilit altında.
final class TestGate: @unchecked Sendable {
    private let lock = NSLock()
    private var opened: Bool
    private var waiting: [CheckedContinuation<Void, Never>] = []

    init(open: Bool = false) { opened = open }

    var isOpen: Bool { lock.withLock { opened } }

    func wait() async {
        await withCheckedContinuation { continuation in
            let pass = lock.withLock { () -> Bool in
                if !opened { waiting.append(continuation) }
                return opened
            }
            if pass { continuation.resume() }
        }
    }

    func open() {
        let ready = lock.withLock { () -> [CheckedContinuation<Void, Never>] in
            defer { waiting = [] }
            opened = true
            return waiting
        }
        ready.forEach { $0.resume() }
    }

    func close() { lock.withLock { opened = false } }
}
