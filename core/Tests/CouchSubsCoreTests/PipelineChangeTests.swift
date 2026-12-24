// SPDX-License-Identifier: AGPL-3.0-only
import XCTest
@testable import CouchSubsCore

final class PipelineChangeTests: XCTestCase {
    private func change(_ edit: (inout UserSettings) -> Void) -> PipelineChange {
        let old = UserSettings()
        var new = old
        edit(&new)
        return PipelineChange(from: old, to: new)
    }

    /// iPhone'da çeviri sürerken oyunun dili değişince hat eski dille okumayı sürdürüyordu.
    func testGameLanguageRebuildsThePipeline() {
        let japanese = change { $0.sourceLanguage = "ja" }
        XCTAssertTrue(japanese.language)
        XCTAssertTrue(japanese.rebuildsPipeline)
        XCTAssertTrue(japanese.changesTranslatorStatus)
    }

    func testEngineModelAndInstructionRebuildThePipeline() {
        for edit in [{ $0.onlineTranslation = true }, { $0.onlineEngine = .gemini }, { $0.geminiModel = "x" }, { $0.geminiPaidTier = true },
                     { $0.openAIModel = "x" }, { $0.claudeModel = "x" }, { $0.deepSeekModel = "x" }, { $0.localAIBaseURL = "x" },
                     { $0.localAIModel = "x" }, { $0.aiInstruction = "x" }] as [(inout UserSettings) -> Void] {
            XCTAssertTrue(change(edit).translator)
            XCTAssertTrue(change(edit).rebuildsPipeline)
        }
        let packOnly = change { $0.packOnlySubtitles = true }
        XCTAssertTrue(packOnly.rebuildsPipeline)
        XCTAssertFalse(packOnly.changesTranslatorStatus)
        XCTAssertTrue(change { $0.fastSubtitleDetection.toggle() }.rebuildsPipeline)
    }

    func testAppearanceAndPoolDoNotRebuildThePipeline() {
        XCTAssertFalse(change { _ in }.rebuildsPipeline)
        XCTAssertFalse(change { $0.sharePool.toggle() }.rebuildsPipeline)
        XCTAssertFalse(change { $0.style.fontSize += 4 }.rebuildsPipeline)
        XCTAssertFalse(change { $0.showSpeakerNames.toggle() }.rebuildsPipeline)
    }
}
