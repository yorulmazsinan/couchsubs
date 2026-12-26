// SPDX-License-Identifier: AGPL-3.0-only

import Foundation
import XCTest
@testable import CouchSubsCore

final class LogFileTests: XCTestCase {
    private var folder = URL(fileURLWithPath: "/")
    private var file: URL { folder.appendingPathComponent("Logs/deneme.log") }

    override func setUp() {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("log-file-\(UUID())")
    }

    override func tearDown() { try? FileManager.default.removeItem(at: folder) }

    private func append(_ log: LogFile, _ line: String, maxBytes: Int = 1 << 20, rotate: (URL) throws -> Void = { _ in }) throws {
        try log.append(Data((line + "\n").utf8), to: file, maxBytes: maxBytes, rotate: rotate)
    }

    private func text() throws -> String { try String(contentsOf: file, encoding: .utf8) }

    /// Her satırda aç-kapa diske 16 KB yazdırıyordu (App Store disk yazma kayıtları, 1.0.28-1.0.30): dosya bir kez açılır,
    /// satır yine hemen dosyada görünür (uygulama çökerse son satırlar kaybolmasın).
    func testStaysOpenAndEveryLineIsReadableAtOnce() throws {
        let log = LogFile()
        for i in 0..<300 {
            try append(log, "satır \(i)")
            if i % 100 == 0 { XCTAssertTrue(try text().hasSuffix("satır \(i)\n")) }
        }
        XCTAssertEqual(log.opens, 1)
        XCTAssertEqual(try text().split(separator: "\n").count, 300)
    }

    func testAppendsToAnExistingFile() throws {
        try append(LogFile(), "önceki oturum")
        try append(LogFile(), "yeni oturum")
        XCTAssertEqual(try text(), "önceki oturum\nyeni oturum\n")
    }

    /// Kullanıcı günlüğü silerse ya da taşırsa sonraki satır yok olan dosyaya değil yenisine yazılır.
    func testDeletedMovedOrReplacedFileIsReopened() throws {
        let log = LogFile()
        try append(log, "bir")
        try FileManager.default.removeItem(at: file.deletingLastPathComponent())
        try append(log, "iki")
        XCTAssertEqual(try text(), "iki\n")
        try FileManager.default.moveItem(at: file, to: folder.appendingPathComponent("yedek.log"))
        try append(log, "üç")
        XCTAssertEqual(try text(), "üç\n")
        try Data("başka\n".utf8).write(to: file, options: .atomic)
        try append(log, "dört")
        XCTAssertEqual(try text(), "başka\ndört\n")
        XCTAssertEqual(log.opens, 4)
    }

    func testRotatesBeforeTheLimitAndContinuesInTheNewFile() throws {
        let log = LogFile()
        var rotated = 0
        for i in 0..<10 {
            try append(log, "satır \(i)", maxBytes: 40) { file in
                rotated += 1
                try FileManager.default.removeItem(at: file)
            }
        }
        // "satır N\n" 9 bayt: 40 bayta dört satır sığar.
        XCTAssertEqual(rotated, 2)
        XCTAssertEqual(try text(), "satır 8\nsatır 9\n")
    }

    /// Yazılamayan yer (klasörün yerinde dosya var) hata verir; yer açılınca sonraki satır yazılır.
    func testRecoversAfterAFailure() throws {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try Data().write(to: folder.appendingPathComponent("Logs"))
        let log = LogFile()
        XCTAssertThrowsError(try append(log, "bir"))
        try FileManager.default.removeItem(at: folder.appendingPathComponent("Logs"))
        try append(log, "iki")
        XCTAssertEqual(try text(), "iki\n")
    }
}
