// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Cihazın konuşabildiği bir Türkçe ses. Cinsiyeti bilinmiyorsa (Android'de sistem söylemez, ölçülür) nil.
public struct SystemVoice: Equatable, Sendable {
    public let id: String
    public let gender: DubbingVoice.Gender?
    /// Ölçülmüş temel frekans (Hz); yalnız Android ölçer, öbür platformlarda nil.
    public let hertz: Double?

    public init(id: String, gender: DubbingVoice.Gender?, hertz: Double? = nil) {
        self.id = id
        self.gender = gender
        self.hertz = hertz
    }
}

/// "Hızlı" seslendirmede bir dublaj sesinin cihazdaki karşılığı: hangi ses, hangi ton ve hız (1 = sesin kendisi).
public struct SystemVoiceChoice: Equatable, Sendable {
    /// nil: cihazın varsayılan Türkçe sesi (ses listesi okunamadı).
    public let id: String?
    public let pitch: Double
    public let rate: Double
}

/// Cihazın sesleri arasından seçim (ortak kural; Windows SystemVoices.cs, Android SystemVoices.kt; ortak deneme dosyası
/// Tests/CouchSubsCoreTests/Fixtures/system-voices.json). Eskiden altı ses de cihazın varsayılan tek sesiydi, yalnız tonu
/// değişiyordu; tonlar erkek bir sese (Microsoft Tolga) göre ayarlıydı. Telefonların ve Mac'in varsayılan Türkçe sesi
/// kadın olduğundan "Erkek" seçilince de kadın sesi duyuluyordu (iki mağaza yorumu).
public enum SystemVoices {
    /// Listenin ilk sesi cihazın varsayılanıdır.
    public static func choose(_ wanted: DubbingVoice, from voices: [SystemVoice]) -> SystemVoiceChoice {
        let slot = DubbingVoice.voices(wanted.gender).firstIndex(of: wanted)!
        let own = ordered(voices.filter { $0.gender == wanted.gender }, wanted.gender)
        if !own.isEmpty {
            let voice = own[slot % own.count]
            // Ses başka bir türle paylaşılmıyorsa olduğu gibi konuşur; paylaşılıyorsa tonla ayrılır.
            let shared = (0..<3).contains { $0 != slot && $0 % own.count == slot % own.count }
            let tone = shared ? wanted.ownTone : (1, 1)
            return SystemVoiceChoice(id: voice.id, pitch: tone.0, rate: tone.1)
        }
        // Bu cinsiyette ses yok: cinsiyeti bilinmeyen ses varsa orta karar, yoksa karşı cinsiyetten belirgin kaydırma.
        if let first = voices.first, voices.allSatisfy({ $0.gender != nil }) {
            return SystemVoiceChoice(id: first.id, pitch: wanted.crossedTone.0, rate: wanted.crossedTone.1)
        }
        let unknown = voices.first { $0.gender == nil }
        return SystemVoiceChoice(id: unknown?.id, pitch: wanted.unknownTone.0, rate: wanted.unknownTone.1)
    }

    /// Cihazda hiç bulunmayan cinsiyet (seslendirme kartındaki not). Liste boşsa ya da bir sesin cinsiyeti bilinmiyorsa
    /// nil: emin olunmayan şey yazılmaz.
    public static func missingGender(in voices: [SystemVoice]) -> DubbingVoice.Gender? {
        let genders = voices.map(\.gender)
        guard !genders.isEmpty, !genders.contains(nil) else { return nil }
        return DubbingVoice.Gender.allCases.first { !genders.contains($0) }
    }

    /// "Erkek 1 (sakin, kalın)" en kalın erkek ses, "Kadın 1 (canlı)" en ince kadın ses olsun; frekansı bilinmeyen
    /// listede cihazın sırası kalır.
    private static func ordered(_ voices: [SystemVoice], _ gender: DubbingVoice.Gender) -> [SystemVoice] {
        guard voices.allSatisfy({ $0.hertz != nil }) else { return voices }
        return voices.enumerated().sorted { a, b in
            let (x, y) = (a.element.hertz!, b.element.hertz!)
            if x != y { return gender == .male ? x < y : x > y }
            return a.offset < b.offset
        }.map(\.element)
    }
}

private extension DubbingVoice {
    /// Kendi cinsiyetinden tek (ya da paylaşılan) ses: küçük fark yeter. Erkek değerleri Microsoft Tolga'da öteden beri
    /// kullanılanlar.
    var ownTone: (Double, Double) {
        switch self {
        case .female1: (1.2, 1.08)
        case .female2: (0.95, 0.95)
        case .female3: (1.08, 1.05)
        case .male1: (0.85, 0.95)
        case .male2: (1.05, 1.15)
        case .male3: (0.95, 1.05)
        }
    }

    /// Karşı cinsiyetin sesinden: kadın değerleri Tolga'da öteden beri kullanılanlar; erkek değerleri 200-220 Hz'lik
    /// kadın sesini 118-145 Hz'e indirir.
    var crossedTone: (Double, Double) {
        switch self {
        case .female1: (1.55, 1.1)
        case .female2: (1.4, 1.0)
        case .female3: (1.48, 1.05)
        case .male1: (0.58, 0.95)
        case .male2: (0.66, 1.15)
        case .male3: (0.62, 1.05)
        }
    }

    /// Cinsiyeti (henüz) bilinmeyen sesten: iki yönde de orta karar.
    var unknownTone: (Double, Double) {
        switch self {
        case .female1: (1.3, 1.1)
        case .female2: (1.15, 1.0)
        case .female3: (1.22, 1.05)
        case .male1: (0.7, 0.95)
        case .male2: (0.82, 1.15)
        case .male3: (0.76, 1.05)
        }
    }
}
