// SPDX-License-Identifier: AGPL-3.0-only

import CouchSubsCore
import XCTest
@testable import CouchSubs

@MainActor
final class RecentSpeechTests: XCTestCase {
    private let clip = SpeechAudio(samples: [0.2, -0.4], sampleRate: 24000)

    func testReplayUsesSameClipOnlyForMatchingVoiceAndPreparedText() async throws {
        let cache = RecentSpeech()
        var calls = 0
        let text = SpeechText.prepare("Buradayım.")
        for (voice, phrase) in [(DubbingVoice.male1, text), (.male1, text), (.female1, text),
                                (.male1, SpeechText.prepare("Buradayım.", emotion: .happy))] {
            let audio = try await cache.audio(voice: voice, text: phrase) {
                calls += 1
                return self.clip
            }
            XCTAssertEqual(audio, clip)
        }
        XCTAssertEqual(calls, 3)
    }

    func testLeastRecentlyUsedClipIsEvictedAndLargeClipDoesNotFlushCache() async throws {
        let cache = RecentSpeech(sampleLimit: 4)
        var misses: [String] = []
        for text in ["A", "B", "A", "C", "long", "A", "B", "long"] {
            _ = try await cache.audio(voice: .male2, text: text) {
                misses.append(text)
                return text == "long" ? SpeechAudio(samples: Array(repeating: 0.1, count: 5), sampleRate: 24000) : self.clip
            }
        }
        XCTAssertEqual(misses, ["A", "B", "C", "long", "B", "long"])
    }

    func testFailedAndEmptyResultsCanBeRetried() async throws {
        let cache = RecentSpeech()
        do {
            _ = try await cache.audio(voice: .female2, text: "Merhaba") { throw CancellationError() }
            XCTFail("İptal edilen üretim sonuç vermemeli")
        } catch is CancellationError {}
        _ = try await cache.audio(voice: .female2, text: "Merhaba") { SpeechAudio(samples: [], sampleRate: 24000) }
        let result = try await cache.audio(voice: .female2, text: "Merhaba") { self.clip }
        XCTAssertEqual(result, clip)
    }

    func testCancellationAfterSynthesisDoesNotPopulateCache() async throws {
        let cache = RecentSpeech()
        let task = Task {
            try await cache.audio(voice: .male1, text: "A") {
                withUnsafeCurrentTask { $0?.cancel() }
                return self.clip
            }
        }
        do {
            _ = try await task.value
            XCTFail("İptal edilen ses saklanmamalı")
        } catch is CancellationError {}
        var called = false
        _ = try await cache.audio(voice: .male1, text: "A") {
            called = true
            return self.clip
        }
        XCTAssertTrue(called)
    }

    func testShortClipsAlsoHaveAnEntryLimit() async throws {
        let cache = RecentSpeech()
        var calls = 0
        for n in Array(0...64) + [64, 0] {
            _ = try await cache.audio(voice: .female3, text: String(n)) {
                calls += 1
                return self.clip
            }
        }
        XCTAssertEqual(calls, 66)
    }
}
