// SPDX-License-Identifier: AGPL-3.0-only

import CouchSubsCore
import XCTest
@testable import CouchSubs

/// Android 11+ kablosuz hata ayıklama formu (#1433): Windows'taki AndroidWirelessTests ile aynı kural; yardımcının hata
/// kodları ve hatırladığı port.
final class AndroidWirelessTests: XCTestCase {
    func testFormNeedsThePortOfWirelessDebugging() {
        XCTAssertNil(AndroidWireless.parse(address: "192.168.1.13", pairAddress: "", code: "").request)
        XCTAssertNotNil(AndroidWireless.parse(address: "", pairAddress: "", code: "").problem)
    }

    func testAlreadyPairedTvNeedsNoCode() {
        XCTAssertEqual(AndroidWireless.parse(address: " 192.168.1.13:46873 ", pairAddress: "", code: "").request,
                       AndroidWireless(host: "192.168.1.13", port: 46873))
    }

    func testCodeNeedsThePairingWindowAndSixDigits() {
        XCTAssertNil(AndroidWireless.parse(address: "192.168.1.13:46873", pairAddress: "", code: "482913").request)
        XCTAssertNil(AndroidWireless.parse(address: "192.168.1.13:46873", pairAddress: "192.168.1.13:37099", code: "4829").request)
        let request = AndroidWireless.parse(address: "192.168.1.13:46873", pairAddress: "192.168.1.13:37099", code: "482 913").request
        XCTAssertEqual(request, AndroidWireless(host: "192.168.1.13", port: 46873, pairPort: 37099, code: "482913"))
        XCTAssertEqual(request?.pairs, true)
        XCTAssertEqual(AndroidWireless.parse(address: "192.168.1.13:46873", pairAddress: "37099", code: "482913").request?.pairPort, 37099)
    }

    func testHelperErrorsOfWirelessDebugging() {
        XCTAssertEqual(TVHelper.error(code: "NotPaired"), .notPaired)
        XCTAssertEqual(TVHelper.error(code: "PairingFailed"), .pairingFailed)
        XCTAssertTrue(TVAppState.failed(.pairingFailed).showsAndroidWirelessForm)
        XCTAssertTrue(TVAppState.devModeOff.showsAndroidWirelessForm)
        XCTAssertFalse(TVAppState.failed(.foreignApp).showsAndroidWirelessForm)
    }

    func testRememberedPortIsReadFromTheHelpersFile() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        XCTAssertNil(AndroidWireless.rememberedPort(host: "192.168.1.13", keyDirectory: directory))
        try Data(#"{"192.168.1.13":46873}"#.utf8).write(to: directory.appendingPathComponent("wireless.json"))
        XCTAssertEqual(AndroidWireless.rememberedPort(host: "192.168.1.13", keyDirectory: directory), 46873)
        XCTAssertNil(AndroidWireless.rememberedPort(host: "192.168.1.14", keyDirectory: directory))
    }
}
