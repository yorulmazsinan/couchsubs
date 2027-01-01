// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import CouchSubsCore

/// PS5'in oturum ortasında tamamen susması ve ağa duyuru (#1862). Ortak deneme dosyası Fixtures/console-silence.json
/// (Windows `ConsoleSilenceTests`, Android `ConsoleSilenceTest` aynı dosyayı okur).
final class ConsoleSilenceTests: XCTestCase {
    private func cases(_ group: String) throws -> [JSON] {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("console-silence.json")
        let fixture = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? JSON)
        let found = try XCTUnwrap(fixture[group] as? [JSON])
        XCTAssertFalse(found.isEmpty)
        return found
    }

    func testSilenceCases() throws {
        for item in try cases("silence") {
            var silence = ConsoleSilence()
            for (index, step) in (item["steps"] as? [JSON] ?? []).enumerated() {
                let label = "\(item["name"] ?? "") #\(index)"
                if let connected = step["connected"] as? Int {
                    silence.connected(atMs: connected)
                    continue
                }
                if let ended = step["ended"] as? Int {
                    XCTAssertEqual(silence.ended(atMs: ended), step["line"] as? String, label)
                    continue
                }
                let notice = step["notice"] as? String
                var asked = 0
                let lines = silence.tick(atMs: try XCTUnwrap(step["at"] as? Int, label),
                                         ages: .init(receivedMs: step["received"] as? Int, heartbeatMs: step["heartbeat"] as? Int,
                                                     pictureMs: step["picture"] as? Int)) {
                    asked += 1
                    return notice == "ok" ? nil : notice
                }
                XCTAssertEqual(lines, step["lines"] as? [String], label)
                XCTAssertEqual(asked, notice == nil ? 0 : 1, label)
                XCTAssertEqual(silence.nextPollMs, step["poll"] as? Int, label)
            }
        }
    }

    func testAddressCases() throws {
        for item in try cases("addresses") {
            let label = "\(item["name"] ?? "")"
            let choice = NetworkNotice.targets(local: try XCTUnwrap(item["local"] as? String), prefix: try XCTUnwrap(item["prefix"] as? Int),
                                               pointToPoint: item["pointToPoint"] as? Bool ?? false,
                                               console: try XCTUnwrap(item["console"] as? String), avoid: item["avoid"] as? [String] ?? [],
                                               round: try XCTUnwrap(item["round"] as? Int))
            switch choice {
            case .targets(let addresses): XCTAssertEqual(addresses, item["expect"] as? [String], label)
            case .refused(let reason): XCTAssertEqual(reason.rawValue, item["expect"] as? String, label)
            }
        }
    }

    /// Ev ağı olmayan yola (burada loopback) hiçbir şey gönderilmez; nedeni döner.
    func testNothingIsSentOutsideTheHomeNetwork() {
        var sender = NetworkNoticeSender()
        // Loopback arayüzü ev ağı adayları arasında yoktur.
        XCTAssertEqual(sender.send(console: "127.0.0.1", avoid: []), NetworkNotice.Refusal.unknownAddress.rawValue)
        XCTAssertEqual(sender.send(console: "ps5.local", avoid: []), NetworkNotice.Refusal.unknownAddress.rawValue)
    }

    /// Gerçek gönderim: yalnız CI makinesinde (geliştiricinin ağına paket gitmesin). Konsol yerine aynı alt ağdaki komşu adres.
    func testNoticeIsSentFromARealInterface() throws {
        try XCTSkipIf(ProcessInfo.processInfo.environment["CI"] == nil, "yalnız CI'da")
        let local = try XCTUnwrap(NetworkAddress.routeSource(to: "1.1.1.1"))
        var octets = local.split(separator: ".").compactMap { Int($0) }
        try XCTSkipUnless(octets.count == 4 && [10, 172, 192].contains(octets[0]), "CI makinesi ev ağı adresi taşımıyor")
        // macOS 15'ten beri komşu adrese paket "Yerel Ağ" iznine bağlı; CI'daki test süreci izin soramaz, "No route to host"
        // alır. Uygulama PS5'e zaten bu izinle bağlanıyor ve ağ taramasında boş adreslere gönderebiliyor. Düz bir soket de boş
        // komşuya gönderemiyorsa neden ortamdır, gönderen kod değil.
        let plain = Self.sendError(to: (octets.dropLast() + [octets[3] == 77 ? 78 : 77]).map(String.init).joined(separator: "."))
        try XCTSkipIf(plain == EHOSTUNREACH, "test sürecinin yerel ağ izni yok")
        octets[3] = octets[3] > 2 ? octets[3] - 1 : octets[3] + 1
        var sender = NetworkNoticeSender()
        XCTAssertNil(sender.send(console: octets.map(String.init).joined(separator: "."), avoid: []))
        XCTAssertNil(sender.send(console: octets.map(String.init).joined(separator: "."), avoid: []))
    }

    /// Adrese bir bayt gönderir; gönderilemediyse errno, gönderildiyse 0.
    private static func sendError(to host: String) -> Int32 {
        let fd = socket(AF_INET, SOCK_DGRAM, 0)
        defer { close(fd) }
        var remote = sockaddr_in()
        remote.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        remote.sin_family = sa_family_t(AF_INET)
        remote.sin_port = UInt16(9).bigEndian
        remote.sin_addr = in_addr(s_addr: inet_addr(host))
        var byte: UInt8 = 0
        let sent = withUnsafePointer(to: &remote) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { sendto(fd, &byte, 1, 0, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        return sent == 1 ? 0 : errno
    }

    /// Duyurular bekçinin 15 sn'sinden önce biter, düzenli aralık konsolun 20 dakikasının çok altındadır.
    func testTimings() {
        XCTAssertLessThan(ConsoleSilence.recoverySteps.last!, 15_000)
        XCTAssertEqual(ConsoleSilence.recoverySteps.first, ConsoleSilence.silentMs)
        XCTAssertLessThanOrEqual(ConsoleSilence.noticeEveryMs * 4, 1_200_000)
    }
}
