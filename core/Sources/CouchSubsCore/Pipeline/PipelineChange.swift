// SPDX-License-Identifier: AGPL-3.0-only
import Foundation

/// Çeviri sürerken değişen ayarın okuma hattını yeniden kurdurup kurdurmadığı (Mac ve iPhone; Android `PipelineInputs`).
/// Hat, okuyucu ve çevirmen baştan kurulur; konsol ve TV bağlantısı kapanmaz.
public struct PipelineChange: Equatable, Sendable {
    /// Çeviri motoru, modeli, yerel sunucusu ya da ek talimatı.
    public let translator: Bool
    /// Oyunun dili ya da çeviri dili: yazı tanıma dili, paketler ve çevirmen birlikte değişir.
    public let language: Bool
    /// "Yalnızca Oyun Paketi".
    public let packOnly: Bool
    /// Altyazının hızlı bulunması (okuma tekrarı).
    public let detection: Bool

    public init(from old: UserSettings, to new: UserSettings) {
        translator = new.onlineTranslation != old.onlineTranslation || new.onlineEngine != old.onlineEngine
            || new.geminiModel != old.geminiModel || new.geminiPaidTier != old.geminiPaidTier
            || new.openAIModel != old.openAIModel || new.claudeModel != old.claudeModel
            || new.deepSeekModel != old.deepSeekModel
            || new.localAIBaseURL != old.localAIBaseURL || new.localAIModel != old.localAIModel
            || new.aiInstruction != old.aiInstruction
        language = new.sourceLanguage != old.sourceLanguage || new.targetLanguage != old.targetLanguage
        packOnly = new.usesPackOnlySubtitles != old.usesPackOnlySubtitles
        detection = new.fastSubtitleDetection != old.fastSubtitleDetection
    }

    public var rebuildsPipeline: Bool { translator || language || packOnly || detection }
    /// Çevirinin hazır olup olmadığı yeniden sorulur (yeni dilin paketi inmemiş olabilir).
    public var changesTranslatorStatus: Bool { translator || language }
}
