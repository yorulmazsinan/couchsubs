// SPDX-License-Identifier: AGPL-3.0-only
import XCTest
@testable import CouchSubsCore

final class WifiLinkTests: XCTestCase {
    func testLine() {
        XCTAssertEqual(WifiLink.line(ghz: "2,4", channel: 1, signal: "-43 dBm", mbps: 144),
                       "Wi-Fi: 2,4 GHz (kanal 1), sinyal -43 dBm, 144 Mbps")
        XCTAssertEqual(WifiLink.line(ghz: "5", channel: nil, signal: nil, mbps: 0), "Wi-Fi: 5 GHz")
    }
}
