// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;

namespace CouchSubs.Core;

/// <summary>
/// Otomatik ekran yazısı alanlarının yeri günlükte (CS-HHF85X tanısı). Portreli bir görev kartının gövdesi soldan kesik
/// okunmuştu; alanın yeri ve solundaki karoların neden alana girmediği günlükte görünmüyordu. Yalnız metin üretir, okumayı
/// değiştirmez. Mac/iPhone (AutoAreaTrace.swift) ve Android (AutoAreaTrace.kt) aynı satırları yazar; ortak deneme dosyası
/// core/Tests/CouchSubsCoreTests/Fixtures/auto-area-trace.json.
/// </summary>
internal static class AutoAreaTrace
{
    /// <summary>Önerilen alan: yeri ve hemen solundaki reddedilmiş karolar (<see cref="LeftRejected"/>).</summary>
    internal readonly record struct Place(CropRegion Region, int Left = 0);

    /// <summary>Satırda en çok bu kadar alanın yeri yazılır.</summary>
    internal const int MaxPlaces = 4;
    /// <summary>Alanın solunda bu kadar sütuna bakılır.</summary>
    internal const int LeftColumns = 3;
    /// <summary>Reddedilen alanın karosu bu kadar süre içinde değiştiyse okunan kare ekrandakinden eski olabilir.</summary>
    internal const long ChangedMs = 1_000;
    /// <summary><see cref="RejectLine"/> en çok bu kadar ms'de bir yazılır.</summary>
    internal const long RejectIntervalMs = 5_000;

    /// <summary>"x 0,53-0,82 y 0,36-0,61".</summary>
    internal static string At(CropRegion region)
    {
        static string F(double value) => value.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');
        return $"x {F(region.Left)}-{F(region.Right)} y {F(region.Top)}-{F(region.Bottom)}";
    }

    /// <summary>
    /// Alanın yazısının (alan yazıdan bir karo geniş tutulur) solundaki <see cref="LeftColumns"/> sütunda, alanın satırlarında
    /// reddedilmiş karo sayısı.
    /// </summary>
    internal static int LeftRejected(CropRegion region, Func<int, int, bool> isRejected)
    {
        const double columns = ScreenTextDetector.Columns, rows = ScreenTextDetector.Rows;
        var text = region.Left + 1 / columns;
        var count = 0;
        for (var row = 0; row < ScreenTextDetector.Rows; row++)
        {
            var y = (row + 0.5) / rows;
            if (y <= region.Top || y >= region.Bottom) continue;
            for (var column = 0; column < ScreenTextDetector.Columns; column++)
            {
                var x = (column + 0.5) / columns;
                if (x < text && x > text - LeftColumns / columns && isRejected(column, row)) count++;
            }
        }
        return count;
    }

    /// <summary>Alan sayısı satırının (<see cref="AutoAreaLog"/>) eki: " (x 0,53-0,82 y 0,36-0,61, solda 3 ret; …), reddedilmiş karo 14".</summary>
    internal static string Places(IReadOnlyList<Place> places, int rejected)
    {
        var list = places.Take(MaxPlaces).Select(place => At(place.Region) + (place.Left > 0 ? $", solda {place.Left} ret" : "")).ToList();
        if (places.Count > MaxPlaces) list.Add($"+{places.Count - MaxPlaces}");
        return (list.Count == 0 ? "" : " (" + string.Join("; ", list) + ")") + (rejected > 0 ? $", reddedilmiş karo {rejected}" : "");
    }

    /// <summary>Alanın satırlarının en az yarısı (en az ikisi) sol kenarda kesikse günlük satırı.</summary>
    internal static string? CutLine(CropRegion region, IReadOnlyList<TextLine> lines)
    {
        var cut = lines.Where(line => RegionWatcher.CutAtAreaLeftEdge(line, region)).ToList();
        if (cut.Count < 2 || cut.Count * 2 < lines.Count) return null;
        var text = cut[0].Text;
        return $"otomatik alan {At(region)}: sol kenarda kesik satır {cut.Count}/{lines.Count} (\"{(text.Length > 30 ? text[..30] : text)}\")";
    }

    /// <summary>Reddedilen alanın karoları az önce değiştiyse günlük satırı. <paramref name="ages"/>: her karonun son değişiminden bu yana geçen ms.</summary>
    internal static string? RejectLine(CropRegion region, IReadOnlyList<long> ages)
    {
        var changed = ages.Where(age => age < ChangedMs).ToList();
        return changed.Count == 0 ? null
            : $"otomatik alan {At(region)}: reddedildi, son 1 sn'de değişen karo {changed.Count}/{ages.Count} (en yenisi {changed.Min()} ms önce)";
    }
}
