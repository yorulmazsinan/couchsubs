// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// GTA 6 haritası ekranda mı: haritanın yazısını (tuş çubuğu, <see cref="UiCommands.IsMapScreen"/>) okuyan alanlar (CS-37EEVX,
/// CS-M56QGJ, Windows beta.135). Yanında liste paneli olmayan haritayı dedektör bulamıyor; harita yalnız okunan yazıdan
/// anlaşılıyordu ve son okumadan 3 sn sonra kapanmış sayılıyordu. Değişmeyen alan yeniden okunmadığı için harita açıkken durum
/// 5,5 sn'de bir gidip geliyordu.
/// <para>Artık yazıyı okuyan alan ekranda durdukça harita sürer (her tur sonunda <see cref="Settle"/>). Alan başka yazı ya da boş
/// okununca harita aynı turda kapanır: altyazı bekletilmez. Alan okunmadan kalktıysa (görev kartı açılınca dedektör alanları
/// yeniden kuruyor) yazıyı başka alanın okuması bir tur beklenir. Alan yalnız başka alana yol verdiyse (<see cref="Release"/>)
/// son okumadan sonra <see cref="HoldMs"/> beklenir. Mac/iPhone (MapWatch.swift) ve Android (MapWatch.kt) aynı; ortak deneme
/// dosyası Fixtures/map-watch.json.</para>
/// Kilitsizdir; <see cref="RegionWatcher"/> kendi kilidi altında kullanır.
/// </summary>
internal sealed class MapWatch
{
    /// <summary>Yazıyı okuyan alan yol verdiyse ya da tur dönmüyorsa harita son okumadan sonra bu kadar süre açık sayılır (ms).</summary>
    internal const long HoldMs = 3000;

    /// <summary>Harita kapandı (günlük).</summary>
    internal const string ClosedLine = "harita kapandı: tuş çubuğu artık okunmuyor";

    private readonly HashSet<string> areas = [];
    private long? seenAt;
    private bool lost;
    /// <summary>Yazıyı okuyan son alan okunmadan kalktı; bir sonraki tura dek beklenir.</summary>
    private bool missing;

    /// <summary>Son okuması haritanın yazısı olan alanlar.</summary>
    internal IReadOnlySet<string> Areas => areas;

    /// <summary>Haritanın yazısı okundu. true: ilk alan (harita yeni açıldı).</summary>
    internal bool Read(string? area, long now)
    {
        seenAt = now;
        lost = missing = false;
        if (area is null) return false;
        var first = areas.Count == 0;
        return areas.Add(area) && first;
    }

    /// <summary>Alanın yazısı artık haritanın yazısı değil (başka yazı, boş okuma).</summary>
    internal void Lose(string area)
    {
        if (areas.Remove(area) && areas.Count == 0) lost = true;
    }

    /// <summary>Alan okunmuyor çünkü yazıyı başka alan okuyor; haritanın kapandığını göstermez.</summary>
    internal void Release(string area) => areas.Remove(area);

    /// <summary>Tur başı: <paramref name="ids"/> bu turda okunan, <paramref name="offered"/> önerilen (yol verenler dahil) alanlar.</summary>
    internal void Keep(IReadOnlySet<string> ids, IReadOnlySet<string> offered)
    {
        if (missing) (missing, lost) = (false, true);
        foreach (var id in areas.Where(id => !ids.Contains(id)).ToList())
        {
            areas.Remove(id);
            if (!offered.Contains(id) && areas.Count == 0) missing = true;
        }
    }

    /// <summary>Tur sonu. true: harita ekranda; false: bu turda kapandı; null: henüz belli değil.</summary>
    internal bool? Settle(long now)
    {
        if (areas.Count > 0)
        {
            seenAt = now;
            lost = missing = false;
            return true;
        }
        if (!lost) return null;
        lost = false;
        seenAt = null;
        return false;
    }

    internal bool Shown(long now) => seenAt is { } at && now - at <= HoldMs;

    internal void Clear()
    {
        areas.Clear();
        seenAt = null;
        lost = missing = false;
    }
}
