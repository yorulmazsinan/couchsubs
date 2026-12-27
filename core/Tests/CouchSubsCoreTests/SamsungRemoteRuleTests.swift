// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import CouchSubsCore

/// sdb açamayınca 8002 uzaktan kumanda bağlantısına geçilsin mi (#1862). Ortak deneme dosyası
/// Fixtures/samsung-remote-rule.json (Windows `SamsungRemoteRuleTests`, Android `SamsungRemoteRuleTest` aynı dosyayı okur).
final class SamsungRemoteRuleTests: XCTestCase {
    private struct Fixture: Decodable {
        struct Step: Decodable {
            let name: String, connected: Bool, asked: Bool, sdb: String, sdbKnown: Bool, waits: Int?, step: String
        }
        struct Ask: Decodable { let name: String, events: [String], asked: Bool, waits: Int }
        struct Line: Decodable { let kind: String, sdb: String?, permission: Bool?, host: String, text: String }
        let steps: [Step], asks: [Ask], lines: [Line]
    }

    private func fixture() throws -> Fixture {
        let url = try XCTUnwrap(Bundle.module.url(forResource: "samsung-remote-rule", withExtension: "json", subdirectory: "Fixtures"))
        return try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: url))
    }

    func testSteps() throws {
        let steps = try fixture().steps
        XCTAssertGreaterThan(steps.count, 5)
        for item in steps {
            let sdb = try XCTUnwrap(SamsungSdbOpen(rawValue: item.sdb))
            XCTAssertEqual(SamsungRemoteRule.step(connected: item.connected, asked: item.asked, sdb: sdb, sdbKnown: item.sdbKnown,
                                                  waits: item.waits ?? 0).rawValue, item.step, item.name)
        }
    }

    func testAsks() throws {
        for item in try fixture().asks {
            let ask = SamsungOpenAsk()
            for event in item.events {
                switch event {
                case "connected": ask.connected()
                case "request": ask.request()
                case "waited": ask.noteWait()
                default: XCTFail(event)
                }
            }
            XCTAssertEqual(ask.asked, item.asked, item.name)
            XCTAssertEqual(ask.waits, item.waits, item.name)
        }
    }

    func testLines() throws {
        for item in try fixture().lines {
            let line: String
            switch item.kind {
            case "remote":
                line = SamsungRemoteRule.remoteLine(host: item.host, sdb: try XCTUnwrap(SamsungSdbOpen(rawValue: item.sdb ?? "")),
                                                    hasPermission: item.permission == true)
            case "wait": line = SamsungRemoteRule.waitLine(host: item.host)
            case "connected": line = SamsungRemoteRule.connectedLine(host: item.host)
            case "notSent": line = SamsungRemoteRule.notSentLine(host: item.host)
            case "sent": line = SamsungRemoteRule.sentLine(host: item.host)
            case "noConnection": line = SamsungRemoteRule.noConnectionLine(host: item.host)
            default: return XCTFail(item.kind)
            }
            XCTAssertEqual(line, item.text)
        }
    }

    // MARK: - Açma yolu

    private final class Remote: TVControlling, @unchecked Sendable {
        var launches = 0
        var closes = 0
        var error: Error?
        func launch(appId: String, params: [String: Any]) async throws {
            if let error { throw error }
            launches += 1
        }
        func foregroundAppId() async throws -> String { "" }
        func close() { closes += 1 }
    }

    /// Açma yolunun sahte TV'si: sdb sonuçları sırayla verilir, 8002 bağlantıları sayılır.
    private final class Path: @unchecked Sendable {
        let host: String
        let remote = Remote()
        let ask = SamsungOpenAsk()
        let knowledge = SamsungAppKnowledge(defaults: nil)
        var current: String
        var sdb: [SamsungSdbOpen] = []
        var sdbHosts: [String] = []
        var remoteConnects = 0
        var searches = 0
        var movesTo: String?
        var connected = false
        var connectsWhileAsking = false
        var remoteError: Error?
        var lines: [String] = []

        init(host: String = "192.168.1.50") {
            self.host = host
            current = host
        }

        func launch() async throws {
            let launcher = SamsungLauncher(openWithSdb: { [self] _ in
                sdbHosts.append(current)
                return sdb.isEmpty ? .unreachable : sdb.removeFirst()
            }, appConnected: { [self] in connected }, resumeWait: .milliseconds(20), poll: .milliseconds(5),
               log: { [self] in lines.append($0) }, currentHost: { [self] in current }, ask: ask, hasPermission: { true },
               relocate: { [self] in
                   searches += 1
                   guard let movesTo else { return false }
                   knowledge.carry(from: current, to: movesTo)
                   current = movesTo
                   return true
               }, knowledge: knowledge, connectRemote: { [self] in
                   remoteConnects += 1
                   if let remoteError { throw remoteError }
                   if connectsWhileAsking { connected = true }
                   return remote
               })
            try await launcher.launch(appId: "x", params: [:])
        }
    }

    private struct Down: Error {}

    /// sdb denenirken uygulama kendisi bağlandı: 8002 hiç açılmaz, deneme başarılıdır.
    func testConnectedAppNeverGetsARemoteConnection() async throws {
        let path = Path()
        path.connected = true
        try await path.launch()
        XCTAssertEqual(path.remoteConnects, 0)
        XCTAssertEqual(path.lines, [SamsungRemoteRule.connectedLine(host: path.host)])
    }

    /// TV izin sorarken uygulama kendisi bağlandı: açma komutu gitmez, bağlantı kapanır, sdb bilgisi kalır.
    func testAppThatConnectsDuringThePermissionPromptGetsNoCommand() async throws {
        let path = Path()
        path.knowledge.markSdb(host: path.host)
        path.connectsWhileAsking = true
        try await path.launch()
        XCTAssertEqual(path.remoteConnects, 1)
        XCTAssertEqual(path.remote.launches, 0)
        XCTAssertEqual(path.remote.closes, 1)
        XCTAssertEqual(path.lines.last, SamsungRemoteRule.notSentLine(host: path.host))
        XCTAssertTrue(path.knowledge.opensWithSdb(host: path.host))
    }

    /// Liste beklenirken bağlandı (`SamsungClient.appConnected`): hata sayılmaz, "gönderildi" yazılmaz.
    func testAppThatConnectsWhileTheListIsReadGetsNoCommand() async throws {
        let path = Path()
        path.remote.error = SamsungClient.SamsungError.alreadyConnected
        try await path.launch()
        XCTAssertEqual(path.lines.last, SamsungRemoteRule.notSentLine(host: path.host))
    }

    /// sdb ile açılan TV'de kısa kesinti: arka plan iki deneme 8002'ye geçmeden bekler, sonra geçer; ulaşılınca sdb bilgisi silinir.
    func testBackgroundWaitsOnATVThatOpensWithSdb() async throws {
        let path = Path()
        path.sdb = [.launched]
        try await path.launch()
        XCTAssertTrue(path.knowledge.opensWithSdb(host: path.host))
        path.ask.connected()

        for _ in 0..<2 {
            do {
                try await path.launch()
                XCTFail("beklemeliydi")
            } catch { XCTAssertTrue(error is SamsungOpenWaiting) }
        }
        XCTAssertEqual(path.remoteConnects, 0)
        XCTAssertEqual(path.searches, 2)
        XCTAssertEqual(path.lines, [SamsungRemoteRule.waitLine(host: path.host)])   // aynı satır yinelenmez

        try await path.launch()
        XCTAssertEqual(path.remoteConnects, 1)
        XCTAssertEqual(path.remote.launches, 1)
        XCTAssertFalse(path.knowledge.opensWithSdb(host: path.host))
        XCTAssertEqual(path.lines.last, SamsungRemoteRule.sentLine(host: path.host))
    }

    /// Kullanıcı istedi ya da çeviri başlıyor: sdb'ye ulaşılamayınca 8002. 8002'ye de ulaşılamadıysa TV ağda değildir, sdb
    /// bilgisi kalır.
    func testAskedOpenUsesTheRemoteAtOnce() async throws {
        let path = Path()
        path.knowledge.markSdb(host: path.host)
        path.remoteError = Down()
        do {
            try await path.launch()
            XCTFail("hata beklenirdi")
        } catch { XCTAssertTrue(error is Down) }
        XCTAssertEqual(path.remoteConnects, 1)
        XCTAssertEqual(path.lines, [SamsungRemoteRule.remoteLine(host: path.host, sdb: .unreachable, hasPermission: true),
                                    SamsungRemoteRule.noConnectionLine(host: path.host)])
        XCTAssertTrue(path.knowledge.opensWithSdb(host: path.host))
    }

    /// sdb'nin hiç çalışmadığı TV'de ve TV sdb'de yanıt verip açmadığında arka plan 8002'yi eskisi gibi kullanır.
    func testBackgroundUsesTheRemoteWhenSdbNeverWorkedOrAnswered() async throws {
        let never = Path()
        never.ask.connected()
        try await never.launch()
        XCTAssertEqual(never.remote.launches, 1)

        let answered = Path()
        answered.knowledge.markSdb(host: answered.host)
        answered.ask.connected()
        answered.sdb = [.failed]
        try await answered.launch()
        XCTAssertEqual(answered.remote.launches, 1)
        XCTAssertTrue(answered.knowledge.opensWithSdb(host: answered.host))
    }

    /// Beklemeden önce TV ağda aranır (8002 açılmadan): yeni adreste sdb ile açılır (Samsung 55QN70F, #1540).
    func testMovedTVIsFoundWithoutTheRemote() async throws {
        let path = Path()
        path.knowledge.markSdb(host: path.host)
        path.ask.connected()
        path.movesTo = "192.168.1.77"
        path.sdb = [.unreachable, .launched]
        try await path.launch()
        XCTAssertEqual(path.sdbHosts, [path.host, "192.168.1.77"])
        XCTAssertEqual(path.remoteConnects, 0)
        XCTAssertTrue(path.knowledge.opensWithSdb(host: "192.168.1.77"))
    }

    /// Bekçi: bekleyen deneme "TV'ye ulaşılamadı" diye bildirilir; uygulama bağlanınca istek biter, `openNow` yeniden ister.
    func testKeeperSharesTheAskWithTheLauncher() async throws {
        let ask = SamsungOpenAsk()
        let connected = Lock(false)
        let results = Lock<[TVOpenProblem?]>([])
        let waiting = Remote()
        waiting.error = SamsungOpenWaiting()
        let keeper = TVKeeper(connect: { waiting }, appId: "x", params: [:], appConnected: { connected.value },
                              onOpenResult: { result in results.update { $0.append(result) } }, ask: ask)
        XCTAssertTrue(ask.asked)
        connected.update { $0 = true }
        await keeper.tick()
        XCTAssertFalse(ask.asked)
        connected.update { $0 = false }
        await keeper.tick()
        XCTAssertEqual(results.value, [.unreachable])
        keeper.reconnect()
        XCTAssertFalse(ask.asked)
        keeper.openNow()
        XCTAssertTrue(ask.asked)
    }

    /// sdb bilgisi saklanır, adresle taşınır ve silinir; "kurulu" bilgisinden bağımsızdır.
    func testSdbKnowledgeIsStoredAndCarried() {
        let defaults = TestDefaults.make("samsung-remote-rule")
        SamsungAppKnowledge(defaults: defaults).markSdb(host: " 192.168.1.50 ")
        let knowledge = SamsungAppKnowledge(defaults: defaults)
        XCTAssertTrue(knowledge.opensWithSdb(host: "192.168.1.50"))
        XCTAssertFalse(knowledge.isKnown(host: "192.168.1.50"))
        knowledge.carry(from: "192.168.1.50", to: "192.168.1.77")
        XCTAssertTrue(knowledge.opensWithSdb(host: "192.168.1.77"))
        XCTAssertFalse(knowledge.isKnown(host: "192.168.1.77"))
        knowledge.forgetSdb(host: "192.168.1.77")
        XCTAssertFalse(SamsungAppKnowledge(defaults: defaults).opensWithSdb(host: "192.168.1.77"))
    }

    /// Bağlanmadan arama yalnız kimliği aynı TV'yi alır ve bağlanma denemesiyle aynı aralığa uyar.
    func testLocatorRelocatesOnlyByIdentity() async {
        let id = "uuid:0a1b2c3d-1111-2222-3333-444455556666"
        let saved = LGTV(name: "Salon", host: "192.168.1.50", brand: .samsung, uuid: id)
        var searches = 0
        var moves: [String] = []
        let locator = TVLocator(tv: saved, connect: { _ in throw Down() }, search: {
            searches += 1
            return [LGTV(name: "Salon", host: "192.168.1.77", brand: .samsung, uuid: id)]
        }, onMoved: { moves.append($0.host) })
        let first = await locator.relocate()
        let second = await locator.relocate()
        XCTAssertTrue(first)
        XCTAssertFalse(second)
        XCTAssertEqual(searches, 1)
        XCTAssertEqual(moves, ["192.168.1.77"])
        XCTAssertEqual(locator.current.host, "192.168.1.77")

        let nameless = TVLocator(tv: LGTV(name: "Salon", host: "192.168.1.50", brand: .samsung), connect: { _ in throw Down() },
                                 search: { [LGTV(name: "Salon", host: "192.168.1.77", brand: .samsung)] }, onMoved: { _ in })
        let guessed = await nameless.relocate()
        XCTAssertFalse(guessed)
    }

    private final class Lock<Value>: @unchecked Sendable {
        private let lock = NSLock()
        private var stored: Value
        init(_ value: Value) { stored = value }
        var value: Value { lock.withLock { stored } }
        func update(_ change: (inout Value) -> Void) { lock.withLock { change(&stored) } }
    }
}
