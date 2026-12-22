// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import CouchSubsCore

/// PS5 "already in use" yeniden denemesinde durum metni (#1920, CS-K9DAPN). Ortak deneme dosyası Fixtures/inuse-retry.json
/// (Windows `InUseRetryTests`, Android `InUseRetryTest` aynı dosyayı okur).
final class InUseRetryTests: XCTestCase {
    private struct Fixture: Decodable {
        struct Case: Decodable {
            let name: String
            let events: [String]
            let releasing: [Bool]
        }
        let releasingTries: Int
        let cases: [Case]
    }

    private func fixture() throws -> Fixture {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("inuse-retry.json")
        return try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: url))
    }

    private func event(_ name: String) -> InUseRetry.Event {
        switch name {
        case "connecting": .connecting
        case "streaming": .streaming
        case "inUse": .inUse
        default: .otherDisconnect
        }
    }

    func testFixtureCases() throws {
        let fixture = try fixture()
        XCTAssertEqual(fixture.releasingTries, InUseRetry.releasingTries)
        for item in fixture.cases {
            XCTAssertEqual(item.events.count, item.releasing.count, item.name)
            var retry = InUseRetry()
            for (index, name) in item.events.enumerated() {
                retry.note(event(name))
                XCTAssertEqual(retry.releasing, item.releasing[index], "\(item.name) #\(index) \(name)")
            }
        }
    }

    func testResetForgetsTheCount() {
        var retry = InUseRetry()
        for _ in 0..<5 { retry.note(.inUse) }
        XCTAssertFalse(retry.releasing)
        retry.reset()
        XCTAssertFalse(retry.releasing)
        retry.note(.inUse)
        XCTAssertTrue(retry.releasing)
    }
}
