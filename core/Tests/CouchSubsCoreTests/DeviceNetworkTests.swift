// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import CouchSubsCore

/// Konsol bağlantısının bu cihazın kendi ağı yüzünden kopması (CS-FP6D4M). Ortak deneme dosyası Fixtures/device-network.json
/// (Windows `DeviceNetworkTests` ve `XboxDeviceNetworkTests`, Android `DeviceNetworkTest` aynı dosyayı okur).
final class DeviceNetworkTests: XCTestCase {
    private func fixture() throws -> JSON {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("device-network.json")
        return try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? JSON)
    }

    func testStateCases() throws {
        let cases = try XCTUnwrap(fixture()["state"] as? [JSON])
        XCTAssertFalse(cases.isEmpty)
        for item in cases {
            var state = DeviceNetworkState()
            for (index, step) in (item["steps"] as? [JSON] ?? []).enumerated() {
                let label = "\(item["name"] ?? "") #\(index)"
                let now = try XCTUnwrap(step["at"] as? Int, label)
                if let online = step["online"] as? Bool {
                    state.update(online: online, atMs: now)
                } else if let cause = step["cause"] as? JSON {
                    let found = state.cause(lastFrameMs: cause["lastFrame"] as? Int, attemptMs: try XCTUnwrap(cause["attempt"] as? Int))
                    let expected = step["expect"] as? JSON
                    XCTAssertEqual(found?.seconds(nowMs: now), expected?["seconds"] as? Int, label)
                    XCTAssertEqual(found.map { $0.returnedMs == nil }, expected?["offline"] as? Bool, label)
                } else {
                    let found = state.retryStep(waitingSinceMs: try XCTUnwrap(step["retrySince"] as? Int, label), nowMs: now)
                    switch step["expect"] {
                    case let ms as Int: XCTAssertEqual(found, .wait(ms: ms), label)
                    case "giveUp" as String: XCTAssertEqual(found, .giveUp, label)
                    default: XCTAssertEqual(found, .ready, label)
                    }
                }
            }
        }
    }

    func testXboxCases() throws {
        let cases = try XCTUnwrap(fixture()["xbox"] as? [JSON])
        XCTAssertFalse(cases.isEmpty)
        for item in cases {
            var now = 0.0
            var machine = XboxSessionMachine(clock: { now })
            for (index, step) in (item["steps"] as? [JSON] ?? []).enumerated() {
                let label = "\(item["name"] ?? "") #\(index)"
                // Saat 0 "görüntü yok" sayılır; anlar bir saniye kaydırılır.
                now = try XCTUnwrap(step["at"] as? Double, label) + 1000
                if step["picture"] != nil {
                    _ = machine.start()
                    _ = machine.played()
                    _ = machine.status("Provisioned", errorDetails: nil)
                    XCTAssertTrue(machine.streaming(), label)
                    continue
                }
                let kind = try XCTUnwrap(XboxErrorKind(rawValue: step["fail"] as? String ?? ""), label)
                let action = machine.fail(kind, step["message"] as? String ?? "", permanent: step["permanent"] as? Bool ?? false,
                                          deviceNetwork: step["device"] as? Bool ?? false)
                let expected = try XCTUnwrap(step["expect"] as? JSON, label)
                XCTAssertEqual(action, .retry(delayMs: expected["delay"] as? Int), label)
                XCTAssertEqual(machine.deviceNetworkAttempt, expected["deviceAttempt"] as? Int, label)
                XCTAssertEqual(machine.dropLimitReached, expected["dropLimit"] as? Bool, label)
                XCTAssertEqual(machine.deviceNetworkLimitReached, expected["deviceLimit"] as? Bool, label)
            }
        }
    }

    func testConsoleCases() throws {
        final class Box: @unchecked Sendable { var online = false; var now = 0 }
        let cases = try XCTUnwrap(fixture()["console"] as? [JSON])
        XCTAssertFalse(cases.isEmpty)
        for item in cases {
            let box = Box()
            let network = DeviceNetwork(clock: { box.now })
            network.attach(box, read: { box.online ? ["192.168.1.40"] : [] })
            var drop = DeviceNetworkDrop()
            for (index, step) in (item["steps"] as? [JSON] ?? []).enumerated() {
                let label = "\(item["name"] ?? "") #\(index)"
                box.now = try XCTUnwrap(step["at"] as? Int, label)
                if let online = step["online"] as? Bool {
                    box.online = online
                    network.refresh()
                    continue
                }
                let event: DeviceNetworkDrop.Event = switch step["event"] as? String {
                case "connecting": .connecting
                case "streaming": .streaming
                case "networkDrop": .networkDrop
                default: .otherDisconnect
                }
                let line = drop.note(event, network: network)
                XCTAssertEqual(drop.active, step["active"] as? Bool, label)
                XCTAssertEqual(line != nil, step["log"] as? Bool ?? false, label)
            }
        }
    }

    func testLogLines() throws {
        let lines = try XCTUnwrap(fixture()["lines"] as? JSON)
        for line in try XCTUnwrap(lines["drop"] as? [JSON]) {
            XCTAssertEqual(DeviceNetworkState.dropLine(seconds: line["seconds"] as? Int ?? 0, offline: line["offline"] as? Bool ?? false,
                                                       attempt: line["attempt"] as? Int ?? 0),
                           line["expect"] as? String)
        }
        let console = try XCTUnwrap(lines["console"] as? JSON)
        XCTAssertEqual(DeviceNetworkState.consoleLine(seconds: console["seconds"] as? Int ?? 0, offline: console["offline"] as? Bool ?? true),
                       console["expect"] as? String)
        let returned = try XCTUnwrap(lines["returned"] as? JSON)
        XCTAssertEqual(DeviceNetworkState.returnedLine(seconds: returned["seconds"] as? Int ?? 0), returned["expect"] as? String)
        XCTAssertEqual(DeviceNetworkState.limitLine, lines["limit"] as? String)
        XCTAssertEqual(DeviceNetworkState.waitLimitLine, lines["waitLimit"] as? String)
    }

    /// Xbox'ın yanıtları (ret, başka yayında, giriş, hata kodu, görüntüsüz bağlantı) cihazın ağına yazılmaz.
    func testAnswersFromTheXboxAreNeverTheDevicesNetwork() {
        for kind in [XboxErrorKind.signInRequired, .noXboxAccount, .busy, .consoleUnavailable, .noFirstFrame, .codeExpired] {
            XCTAssertFalse(XboxSessionMachine.canBeDeviceNetwork(kind, "x"), kind.rawValue)
        }
        XCTAssertFalse(XboxSessionMachine.canBeDeviceNetwork(.service, "Xbox service HTTP 500: {\"code\":\"X1\"}"))
        XCTAssertFalse(XboxSessionMachine.canBeDeviceNetwork(.timeout, "Timed out waiting for Cloud Streaming Service to be ready"))
        XCTAssertTrue(XboxSessionMachine.canBeDeviceNetwork(.network, "The Internet connection appears to be offline."))
    }

    /// İzleyici `DeviceNetwork`ü besler; durunca (ya da hiç yokken) ağ hep var sayılır.
    func testWatcherFeedsTheNetwork() {
        final class Box: @unchecked Sendable { var addresses = ["192.168.1.40"]; var now = 1000 }
        let box = Box()
        let network = DeviceNetwork(clock: { box.now })
        XCTAssertNil(network.cause(lastFrameMs: nil, attemptMs: 0))
        let watcher = SenderAddressWatcher(read: { box.addresses }, network: network) { _, _ in }
        watcher.start()
        box.now = 5000
        box.addresses = ["169.254.10.2"]
        XCTAssertEqual(network.retryStep(waitingSinceMs: 5000), .wait(ms: DeviceNetworkState.pollMs))
        XCTAssertTrue(network.isOffline)
        box.now = 17_000
        box.addresses = ["192.168.1.40"]
        let cause = network.cause(lastFrameMs: 4000, attemptMs: 1000)
        XCTAssertEqual(cause?.seconds, 12)
        XCTAssertEqual(cause?.offline, false)
        XCTAssertEqual(network.lastOutageSeconds, 12)
        box.addresses = []
        watcher.stop()
        XCTAssertNil(network.cause(lastFrameMs: 4000, attemptMs: 1000))
        XCTAssertEqual(network.retryStep(waitingSinceMs: 17_000), .ready)
    }

    /// Yeni izleyici eskisi durmadan başladıysa eskisinin durması yenisini etkilemez.
    func testOldWatcherStoppingLeavesTheNewOne() {
        final class Box: @unchecked Sendable { var addresses = ["192.168.1.40"]; var now = 1000 }
        let box = Box()
        let network = DeviceNetwork(clock: { box.now })
        let old = SenderAddressWatcher(read: { ["10.0.0.2"] }, network: network) { _, _ in }
        let new = SenderAddressWatcher(read: { box.addresses }, network: network) { _, _ in }
        old.start()
        new.start()
        old.stop()
        box.addresses = []
        box.now = 9000
        XCTAssertEqual(network.cause(lastFrameMs: nil, attemptMs: 2000)?.offline, true)
        new.stop()
    }
}
