// SPDX-License-Identifier: AGPL-3.0-only

import CouchSubsCore

/// Aynı oturumda tekrar duyulan replikler için, diske yazılmayan küçük bir önbellek.
/// Seslendirme tamamlandıktan sonra saklanır; hata ve iptaller sonraki denemeyi engellemez.
@MainActor
final class RecentSpeech {
    private struct Clip {
        let voice: DubbingVoice
        let text: String
        let audio: SpeechAudio
    }

    private let sampleLimit: Int
    private var samples = 0
    private var clips: [Clip] = []

    // 16 MiB Float örneği; çok kısa replikler için ayrıca 64 kayıt sınırı.
    init(sampleLimit: Int = 4 * 1024 * 1024) {
        self.sampleLimit = sampleLimit
    }

    func audio(voice: DubbingVoice, text: String, synthesize: () async throws -> SpeechAudio) async throws -> SpeechAudio {
        try Task.checkCancellation()
        if let index = clips.firstIndex(where: { $0.voice == voice && $0.text == text }) {
            let clip = clips.remove(at: index)
            clips.append(clip)
            return clip.audio
        }

        let audio = try await synthesize()
        try Task.checkCancellation()
        let count = audio.samples.count
        guard count > 0, count <= sampleLimit, audio.sampleRate > 0 else { return audio }
        // Üretim sırasında aynı replik başka bir işte tamamlanmış olabilir.
        guard !clips.contains(where: { $0.voice == voice && $0.text == text }) else { return audio }
        while samples + count > sampleLimit || clips.count >= 64 {
            samples -= clips.removeFirst().audio.samples.count
        }
        clips.append(Clip(voice: voice, text: text, audio: audio))
        samples += count
        return audio
    }
}
