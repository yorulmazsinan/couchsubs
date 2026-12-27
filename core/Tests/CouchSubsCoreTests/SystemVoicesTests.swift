// SPDX-License-Identifier: AGPL-3.0-only

import AVFoundation
import XCTest
@testable import CouchSubsCore

/// "Hızlı" seslendirme: cihazın hangi sesi hangi tonla konuşur. Ortak deneme dosyası Fixtures/system-voices.json (Windows
/// SystemVoicesTests.cs ve Android SystemVoicesTest.kt aynı dosyayı okur).
final class SystemVoicesTests: XCTestCase {
    private struct Vectors: Decodable {
        struct Voice: Decodable { let id: String; let gender: DubbingVoice.Gender?; let hertz: Double? }
        struct Pick: Decodable { let voice: DubbingVoice; let id: String?; let pitch: Double; let rate: Double }
        struct Case: Decodable { let name: String; let voices: [Voice]; let missing: DubbingVoice.Gender?; let picks: [Pick] }
        let cases: [Case]
    }

    func testSharedVectors() throws {
        let url = Bundle.module.url(forResource: "Fixtures", withExtension: nil)!.appendingPathComponent("system-voices.json")
        let cases = try JSONDecoder().decode(Vectors.self, from: Data(contentsOf: url)).cases
        XCTAssertGreaterThan(cases.count, 5)
        for item in cases {
            let voices = item.voices.map { SystemVoice(id: $0.id, gender: $0.gender, hertz: $0.hertz) }
            XCTAssertEqual(SystemVoices.missingGender(in: voices), item.missing, item.name)
            XCTAssertEqual(item.picks.map(\.voice), DubbingVoice.allCases, item.name)
            for pick in item.picks {
                XCTAssertEqual(SystemVoices.choose(pick.voice, from: voices),
                               SystemVoiceChoice(id: pick.id, pitch: pick.pitch, rate: pick.rate), "\(item.name): \(pick.voice)")
            }
        }
    }

    // MARK: - Cihazın listesi

    private func found(_ id: String, _ gender: DubbingVoice.Gender?, quality: Int = 1, special: Bool = false) -> SystemVoiceList.Found {
        .init(id: id, gender: gender, quality: quality, special: special)
    }

    func testDefaultVoiceComesFirstAndOnePersonCountsOnce() {
        let voices = SystemVoiceList.usable([
            found("com.apple.voice.super-compact.tr-TR.Yelda", .female),
            found("com.apple.voice.enhanced.tr-TR.Yelda", .female, quality: 2),
            found("com.apple.voice.enhanced.tr-TR.Cem", .male, quality: 2),
            found("com.apple.voice.compact.tr-TR.Yelda", .female),
        ], standard: "com.apple.voice.compact.tr-TR.Yelda")
        XCTAssertEqual(voices.map(\.id), ["com.apple.voice.compact.tr-TR.Yelda", "com.apple.voice.enhanced.tr-TR.Cem"])
        XCTAssertNil(SystemVoices.missingGender(in: voices))
    }

    func testEffectAndPersonalVoicesAreNotUsed() {
        let voices = SystemVoiceList.usable([
            found("com.apple.eloquence.tr-TR.Eddy", .male, special: true),
            found("com.apple.voice.compact.tr-TR.Yelda", .female),
        ], standard: nil)
        XCTAssertEqual(voices.map(\.id), ["com.apple.voice.compact.tr-TR.Yelda"])
        XCTAssertEqual(SystemVoices.missingGender(in: voices), .male)
    }

    // MARK: - Apple'ın tonu

    func testDeepToneIsPlayedSlowerInTheSameTime() {
        // Kendi cinsiyetinin küçük farkları ve inceltme olduğu gibi sentezleyiciye gider.
        for pitch in [0.85, 0.95, 1.05, 1.55] {
            let tone = SystemSpeech.tone(pitch: pitch, rate: 1.05)
            XCTAssertEqual(tone.multiplier, pitch)
            XCTAssertEqual(tone.rate, 1.05)
            XCTAssertEqual(tone.playback, 1)
        }
        let deep = SystemSpeech.tone(pitch: 0.58, rate: 0.95)
        XCTAssertEqual(deep.multiplier, 0.5)
        XCTAssertEqual(deep.playback, 0.7366, accuracy: 0.0001)
        XCTAssertEqual(deep.rate, 1.0755, accuracy: 0.0001)
        XCTAssertLessThan(deep.playback, SystemSpeech.tone(pitch: 0.62, rate: 1).playback)
        XCTAssertLessThan(SystemSpeech.tone(pitch: 0.62, rate: 1).playback, SystemSpeech.tone(pitch: 0.66, rate: 1).playback)
    }

    func testSlowedAudioIsDeeperAndLonger() {
        let rate = 22050
        let tone = SpeechAudio(samples: (0..<rate).map { Float(sin(2 * .pi * 200 * Double($0) / Double(rate))) }, sampleRate: rate)
        let slowed = tone.slowed(to: 0.75)
        XCTAssertEqual(slowed.sampleRate, rate)
        XCTAssertEqual(slowed.duration, 1 / 0.75, accuracy: 0.001)
        // 200 Hz × 0,75 = 150 Hz: saniyede 150 yükselen geçiş.
        let crossings = zip(slowed.samples, slowed.samples.dropFirst()).filter { $0 < 0 && $1 >= 0 }.count
        XCTAssertEqual(Double(crossings) / slowed.duration, 150, accuracy: 1)
        XCTAssertEqual(tone.slowed(to: 1), tone)
        XCTAssertEqual(SpeechAudio(samples: [], sampleRate: rate).slowed(to: 0.5).samples, [])
    }

    // MARK: - Sesin toplanması

    private func buffer(_ count: AVAudioFrameCount) -> AVAudioPCMBuffer {
        let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: 22050, channels: 1, interleaved: false)!
        let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: max(count, 1))!
        buffer.frameLength = count
        for index in 0..<Int(count) { buffer.floatChannelData![0][index] = 0.5 }
        return buffer
    }

    private func collect(_ feed: (SampleCollector, AVSpeechUtterance) -> Void) async -> SpeechAudio? {
        let utterance = AVSpeechUtterance(string: "Merhaba")
        let collector = SampleCollector(utterance)
        return await withCheckedContinuation { continuation in
            collector.begin(continuation)
            feed(collector, utterance)
        }
    }

    /// macOS 27 boş son parça göndermiyor: cümle didFinish ile bitmeli (yoksa "Hızlı" ses hiç çalmıyordu).
    @MainActor
    func testSpeechEndsWithTheFinishNotice() async {
        let synthesizer = AVSpeechSynthesizer()
        let audio = await collect { collector, utterance in
            collector.add(buffer(100))
            collector.speechSynthesizer(synthesizer, didFinish: AVSpeechUtterance(string: "önceki cümle"))
            collector.add(buffer(50))
            collector.speechSynthesizer(synthesizer, didFinish: utterance)
        }
        XCTAssertEqual(audio?.samples.count, 150)
    }

    /// Bildirimden sonra gelen parçalar da cümleye girer.
    @MainActor
    func testBuffersAfterTheFinishNoticeAreKept() async {
        let synthesizer = AVSpeechSynthesizer()
        let audio = await collect { collector, utterance in
            collector.add(buffer(100))
            collector.speechSynthesizer(synthesizer, didFinish: utterance)
            for step in 1...3 {
                let late = buffer(10)
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.01 * Double(step)) { collector.add(late) }
            }
        }
        XCTAssertEqual(audio?.samples.count, 130)
    }

    @MainActor
    func testSpeechEndsWithTheEmptyBufferOnOlderSystems() async {
        let audio = await collect { collector, _ in
            collector.add(buffer(100))
            collector.add(buffer(0))
        }
        XCTAssertEqual(audio?.samples.count, 100)
    }

    @MainActor
    func testAbandonedSpeechReturnsNothing() async {
        let audio = await collect { collector, _ in
            collector.add(buffer(100))
            collector.abandon()
        }
        XCTAssertNil(audio)
    }
}
