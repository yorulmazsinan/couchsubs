// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core.Dubbing;

/// <summary>Cihazın konuşabildiği bir Türkçe ses. Cinsiyeti bilinmiyorsa null; Hertz (ölçülmüş temel frekans) yalnız Android'de.</summary>
public sealed record SystemVoice(string Id, VoiceGender? Gender, double? Hertz = null);

/// <summary>"Hızlı" seslendirmede bir dublaj sesinin cihazdaki karşılığı: hangi ses, hangi ton ve hız (1 = sesin kendisi).
/// Id null: cihazın varsayılan Türkçe sesi (ses listesi okunamadı).</summary>
public sealed record SystemVoiceChoice(string? Id, double Pitch, double Rate);

/// <summary>
/// Cihazın sesleri arasından seçim (ortak kural; Mac/iPhone SystemVoices.swift, Android SystemVoices.kt; ortak deneme
/// dosyası core/Tests/CouchSubsCoreTests/Fixtures/system-voices.json). Eskiden altı ses de cihazın varsayılan tek sesiydi,
/// yalnız tonu değişiyordu; tonlar erkek bir sese (Microsoft Tolga) göre ayarlıydı. Windows'ta yalnız Tolga varken duyulan
/// sonuç aynı kalır; sisteme başka bir Türkçe ses eklenirse cinsiyetine göre o kullanılır.
/// </summary>
public static class SystemVoices
{
    /// <summary>Listenin ilk sesi cihazın varsayılanıdır.</summary>
    public static SystemVoiceChoice Choose(DubbingVoice wanted, IReadOnlyList<SystemVoice> voices)
    {
        var gender = wanted.Gender();
        var slot = Array.IndexOf(DubbingVoices.Of(gender), wanted);
        var own = Ordered([.. voices.Where(voice => voice.Gender == gender)], gender);
        if (own.Count > 0)
        {
            var voice = own[slot % own.Count];
            // Ses başka bir türle paylaşılmıyorsa olduğu gibi konuşur; paylaşılıyorsa tonla ayrılır.
            var shared = Enumerable.Range(0, 3).Any(other => other != slot && other % own.Count == slot % own.Count);
            var (pitch, rate) = shared ? OwnTone(wanted) : (1, 1);
            return new SystemVoiceChoice(voice.Id, pitch, rate);
        }
        // Bu cinsiyette ses yok: cinsiyeti bilinmeyen ses varsa orta karar, yoksa karşı cinsiyetten belirgin kaydırma.
        if (voices.Count > 0 && voices.All(voice => voice.Gender is not null))
        {
            var (pitch, rate) = CrossedTone(wanted);
            return new SystemVoiceChoice(voices[0].Id, pitch, rate);
        }
        var unknown = UnknownTone(wanted);
        return new SystemVoiceChoice(voices.FirstOrDefault(voice => voice.Gender is null)?.Id, unknown.Pitch, unknown.Rate);
    }

    /// <summary>Cihazda hiç bulunmayan cinsiyet (seslendirme kartındaki not). Liste boşsa ya da bir sesin cinsiyeti
    /// bilinmiyorsa null: emin olunmayan şey yazılmaz.</summary>
    public static VoiceGender? MissingGender(IReadOnlyList<SystemVoice> voices)
    {
        if (voices.Count == 0 || voices.Any(voice => voice.Gender is null)) return null;
        foreach (var gender in Enum.GetValues<VoiceGender>())
            if (voices.All(voice => voice.Gender != gender)) return gender;
        return null;
    }

    /// <summary>"Erkek 1 (sakin, kalın)" en kalın erkek ses, "Kadın 1 (canlı)" en ince kadın ses olsun; frekansı bilinmeyen
    /// listede cihazın sırası kalır.</summary>
    private static List<SystemVoice> Ordered(List<SystemVoice> voices, VoiceGender gender)
    {
        if (voices.Any(voice => voice.Hertz is null)) return voices;
        return [.. gender == VoiceGender.Male ? voices.OrderBy(voice => voice.Hertz) : voices.OrderByDescending(voice => voice.Hertz)];
    }

    /// <summary>Kendi cinsiyetinden tek (ya da paylaşılan) ses: küçük fark yeter. Erkek değerleri Microsoft Tolga'da öteden
    /// beri kullanılanlar.</summary>
    private static (double Pitch, double Rate) OwnTone(DubbingVoice voice) => voice switch
    {
        DubbingVoice.Female1 => (1.2, 1.08),
        DubbingVoice.Female2 => (0.95, 0.95),
        DubbingVoice.Female3 => (1.08, 1.05),
        DubbingVoice.Male1 => (0.85, 0.95),
        DubbingVoice.Male2 => (1.05, 1.15),
        _ => (0.95, 1.05),
    };

    /// <summary>Karşı cinsiyetin sesinden: kadın değerleri Tolga'da öteden beri kullanılanlar; erkek değerleri 200-220 Hz'lik
    /// kadın sesini 118-145 Hz'e indirir.</summary>
    private static (double Pitch, double Rate) CrossedTone(DubbingVoice voice) => voice switch
    {
        DubbingVoice.Female1 => (1.55, 1.1),
        DubbingVoice.Female2 => (1.4, 1.0),
        DubbingVoice.Female3 => (1.48, 1.05),
        DubbingVoice.Male1 => (0.58, 0.95),
        DubbingVoice.Male2 => (0.66, 1.15),
        _ => (0.62, 1.05),
    };

    /// <summary>Cinsiyeti (henüz) bilinmeyen sesten: iki yönde de orta karar.</summary>
    private static (double Pitch, double Rate) UnknownTone(DubbingVoice voice) => voice switch
    {
        DubbingVoice.Female1 => (1.3, 1.1),
        DubbingVoice.Female2 => (1.15, 1.0),
        DubbingVoice.Female3 => (1.22, 1.05),
        DubbingVoice.Male1 => (0.7, 0.95),
        DubbingVoice.Male2 => (0.82, 1.15),
        _ => (0.76, 1.05),
    };
}
