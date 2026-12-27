// SPDX-License-Identifier: AGPL-3.0-only

import AVFoundation
import Foundation

/// Cihazın kendi sesiyle okunacak cümle. `playback` 1'den küçükse ses çevrildikten sonra o oranda yavaş çalınır (kalınlaşır).
public struct SystemUtterance {
    public let utterance: AVSpeechUtterance
    public let playback: Double
}

/// Cihazın kendi Türkçe sesiyle dublaj ("Hızlı"; Windows'ta Microsoft Tolga, Android'de TextToSpeech): Mac ve iPhone
/// AVSpeechSynthesizer kullanır. İndirme gerekmez; karakterler cihazdaki seslerle, ses yetmezse ton ve hızla ayrılır
/// (`SystemVoices`).
public enum SystemSpeech {
    /// Cihazda Türkçe ses var mı (yoksa sistemin varsayılan sesi Türkçeyi yabancı aksanla okur).
    public static var hasTurkishVoice: Bool { SystemVoiceList.defaultVoice != nil }

    /// Ses listesini arka planda okur. Dublaj kurulurken çağrılır ki ilk cümle doğru sesle konuşulsun.
    public static func prepare() { SystemVoiceList.shared.refresh() }

    /// Ses listesini yeniden okuyup cihazda hiç bulunmayan cinsiyeti döner (seslendirme kartındaki not).
    public static func missingGender() async -> DubbingVoice.Gender? {
        await withCheckedContinuation { continuation in
            SystemVoiceList.shared.refresh { continuation.resume(returning: SystemVoices.missingGender(in: $0)) }
        }
    }

    /// Okunacak cümle. Duygu etiketi ("[kızgın]") yalnız Pocket TTS içindir; sistem sesi onu yüksek sesle okurdu.
    public static func utterance(_ turkish: String, voice: DubbingVoice) -> SystemUtterance {
        let list = SystemVoiceList.shared.current()
        let choice = SystemVoices.choose(voice, from: list.voices)
        let utterance = AVSpeechUtterance(string: SpeechText.prepare(turkish))
        utterance.voice = choice.id.flatMap { list.objects[$0] } ?? SystemVoiceList.defaultVoice
        let tone = Self.tone(pitch: choice.pitch, rate: choice.rate)
        utterance.pitchMultiplier = Float(min(max(tone.multiplier, 0.5), 2.0))
        utterance.rate = min(max(AVSpeechUtteranceDefaultSpeechRate * Float(tone.rate), AVSpeechUtteranceMinimumSpeechRate),
                             AVSpeechUtteranceMaximumSpeechRate)
        return SystemUtterance(utterance: utterance, playback: tone.playback)
    }

    /// Ortak tonun Apple karşılığı. `pitchMultiplier` inceltirken doğrusaldır, kalınlaştırırken neredeyse etkisiz: Yelda'nın
    /// temel frekansı 204 Hz, 0,85'te 197, 0,5'te bile 178 Hz (Mac'te ölçüldü); erkek sesi böyle çıkmaz. Belirgin
    /// kalınlaştırmanın kalanını yavaş çalma verir (Erkek 1/3/2: 131, 140, 149 Hz), gırtlak tınısı da erkeğe yaklaşır;
    /// konuşma o kadar hızlı okutulur ki süre aynı kalsın (hız çarpanındaki her 0,1 konuşmayı yaklaşık %28 hızlandırır).
    static func tone(pitch: Double, rate: Double) -> (multiplier: Double, rate: Double, playback: Double) {
        let playback = pitch * 1.27
        guard playback < 1 else { return (pitch, rate, 1) }
        return (0.5, rate + (1 / playback - 1) / 2.85, playback)
    }

    /// Cümleyi çalmadan sese çevirir (TV'ye gidecek WAV için örnekler toplanır). Ses çıkmazsa, iş iptal edilirse ya da aynı
    /// okuyucuyla yeni bir cümle başlarsa nil.
    @MainActor
    public static func render(_ speech: SystemUtterance, with synthesizer: AVSpeechSynthesizer) async -> SpeechAudio? {
        let collector = SampleCollector(speech.utterance)
        let audio = await withTaskCancellationHandler {
            await withCheckedContinuation { (continuation: CheckedContinuation<SpeechAudio?, Never>) in
                collector.begin(continuation)
                (synthesizer.delegate as? SampleCollector)?.abandon()
                synthesizer.delegate = collector
                synthesizer.write(speech.utterance) { buffer in collector.add(buffer) }
            }
        } onCancel: {
            collector.abandon()
        }
        // Delegate kendiliğinden boşalmıyor: bırakılmış toplayıcının adresi yeni cümleninkine denk gelebiliyor.
        if synthesizer.delegate === collector { synthesizer.delegate = nil }
        return audio?.slowed(to: speech.playback)
    }
}

/// Cihazdaki Türkçe sesler. Liste ana iş parçacığını bekletmez: arka planda okunur, okunana dek varsayılan ses kullanılır.
/// Kullanıcı çalışırken ses indirebildiğinden 5 dakikada bir ve kart açılınca yeniden okunur.
final class SystemVoiceList: @unchecked Sendable {
    static let shared = SystemVoiceList()

    struct Found {
        let id: String
        let gender: DubbingVoice.Gender?
        let quality: Int
        /// Yenilik/efekt sesi, Eloquence ya da kullanıcının Kişisel Sesi: dublajda kullanılmaz.
        let special: Bool
    }

    private let lock = NSLock()
    private let queue = DispatchQueue(label: "com.couchsubs.system-voices", qos: .utility)
    private var voices: [SystemVoice]?
    private var objects: [String: AVSpeechSynthesisVoice] = [:]
    private var readAt = Date.distantPast
    private var reading = false

    static var defaultVoice: AVSpeechSynthesisVoice? {
        AVSpeechSynthesisVoice(language: "tr-TR")
            ?? AVSpeechSynthesisVoice.speechVoices().first { $0.language.hasPrefix("tr") }
    }

    func current() -> (voices: [SystemVoice], objects: [String: AVSpeechSynthesisVoice]) {
        lock.lock()
        let (known, objects) = (voices, objects)
        let stale = !reading && Date().timeIntervalSince(readAt) > 300
        if stale { reading = true }
        lock.unlock()
        if stale { refresh() }
        if let known { return (known, objects) }
        guard let voice = Self.defaultVoice else { return ([], [:]) }
        return ([SystemVoice(id: voice.identifier, gender: Self.gender(voice))], [voice.identifier: voice])
    }

    func refresh(_ done: (@Sendable ([SystemVoice]) -> Void)? = nil) {
        queue.async { [self] in
            let found = AVSpeechSynthesisVoice.speechVoices().filter { $0.language.hasPrefix("tr") }
            let standard = AVSpeechSynthesisVoice(language: "tr-TR")?.identifier
            let voices = Self.usable(found.map {
                Found(id: $0.identifier, gender: Self.gender($0), quality: $0.quality.rawValue, special: Self.isSpecial($0))
            }, standard: standard)
            lock.lock()
            self.voices = voices.isEmpty ? nil : voices
            objects = Dictionary(found.map { ($0.identifier, $0) }, uniquingKeysWith: { first, _ in first })
            readAt = Date()
            reading = false
            lock.unlock()
            done?(voices)
        }
    }

    /// Varsayılan ses başta, sonra kalitesi yüksek olandan başlayarak öbürleri. Aynı kişinin küçük/geliştirilmiş sürümleri
    /// (Yelda compact, super-compact, enhanced) ayrı ses sayılmaz: iki karakter aynı kişiyle konuşurdu.
    static func usable(_ found: [Found], standard: String?) -> [SystemVoice] {
        var people = Set<String>()
        return found.filter { !$0.special }
            .sorted { a, b in
                if (a.id == standard) != (b.id == standard) { return a.id == standard }
                return a.quality != b.quality ? a.quality > b.quality : a.id < b.id
            }
            .filter { people.insert(person($0.id)).inserted }
            .map { SystemVoice(id: $0.id, gender: $0.gender) }
    }

    private static func person(_ id: String) -> String {
        id.replacingOccurrences(of: "super-compact|compact|enhanced|premium", with: "", options: .regularExpression)
    }

    private static func gender(_ voice: AVSpeechSynthesisVoice) -> DubbingVoice.Gender? {
        switch voice.gender {
        case .male: .male
        case .female: .female
        default: nil
        }
    }

    private static func isSpecial(_ voice: AVSpeechSynthesisVoice) -> Bool {
        if voice.identifier.hasPrefix("com.apple.eloquence") { return true }
        if #available(macOS 14, iOS 17, *) {
            return !voice.voiceTraits.isDisjoint(with: [.isNoveltyVoice, .isPersonalVoice])
        }
        return false
    }
}

/// AVSpeechSynthesizer.write'ın parçalarını toplar. Sesin bittiğini eski sistemler boş parçayla bildirir; macOS 27 boş parça
/// göndermiyor, yalnız didFinish geliyor (bekleyen cümle hiç bitmiyor, "Hızlı" ses hiç çalmıyordu). Hangisi önce gelirse.
final class SampleCollector: NSObject, AVSpeechSynthesizerDelegate, @unchecked Sendable {
    private let utterance: AVSpeechUtterance
    private var continuation: CheckedContinuation<SpeechAudio?, Never>?
    private var abandoned = false
    private var samples: [Float] = []
    private var sampleRate = 22050
    private let lock = NSLock()

    init(_ utterance: AVSpeechUtterance) { self.utterance = utterance }

    func begin(_ continuation: CheckedContinuation<SpeechAudio?, Never>) {
        lock.lock()
        defer { lock.unlock() }
        if abandoned { return continuation.resume(returning: nil) }
        self.continuation = continuation
    }

    /// Sonucu artık beklenmiyor.
    func abandon() {
        lock.lock()
        defer { lock.unlock() }
        abandoned = true
        samples = []
        finish()
    }

    func add(_ buffer: AVAudioBuffer) {
        lock.lock()
        defer { lock.unlock() }
        guard continuation != nil else { return }
        guard let pcm = buffer as? AVAudioPCMBuffer else { return finish() }
        if pcm.frameLength == 0 { return finish() }
        sampleRate = Int(pcm.format.sampleRate)
        let count = Int(pcm.frameLength)
        if let data = pcm.floatChannelData {
            samples.append(contentsOf: UnsafeBufferPointer(start: data[0], count: count))
        } else if let data = pcm.int16ChannelData {
            samples.append(contentsOf: UnsafeBufferPointer(start: data[0], count: count).map { Float($0) / 32768 })
        } else if let data = pcm.int32ChannelData {
            samples.append(contentsOf: UnsafeBufferPointer(start: data[0], count: count).map { Float($0) / 2_147_483_648 })
        }
    }

    func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didFinish utterance: AVSpeechUtterance) { ended(utterance) }
    func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didCancel utterance: AVSpeechUtterance) { ended(utterance) }

    private func ended(_ utterance: AVSpeechUtterance) {
        guard utterance === self.utterance else { return }
        settle(after: -1)
    }

    /// Bildirimden sonra parça gelmeye devam ederse cümle kesilmesin: 30 ms boyunca yeni parça gelmeyince biter.
    private func settle(after count: Int) {
        lock.lock()
        defer { lock.unlock() }
        guard continuation != nil else { return }
        guard samples.count != count else { return finish() }
        let received = samples.count
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.03) { [self] in settle(after: received) }
    }

    /// Kilit altında çağrılır.
    private func finish() {
        guard let continuation else { return }
        self.continuation = nil
        continuation.resume(returning: samples.isEmpty ? nil : SpeechAudio(samples: samples, sampleRate: sampleRate))
    }
}
