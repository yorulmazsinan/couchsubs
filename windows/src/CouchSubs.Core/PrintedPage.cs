// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// Oyuncunun elinde ya da masada duran basılı sayfa (kitap, dergi, mektup). #1385 (Android, Xbox, GTA 6 "PASSION B.C."
/// kitabı): kitap açılınca iki sayfası görünür (loş ışık, hafif eğik, koyu yazı); "SHOW TEXT" aynı metni yanda düz bir
/// okuma panelinde açar. Sayfanın yazısı otomatik ekran yazısına, hazır alanlara ve altyazı hattına giriyor, aynı metin
/// panelden ve sayfadan iki kez, sayfadan yarım yarım çevrilip üst üste çiziliyordu; ekran da menü sayılıp ("kâğıt kartı")
/// kitap kapanana dek menü kalıyor, altyazı bekletiliyordu.
/// Sayfa çevrilmez: yazısı eğik ve perspektiflidir, her okumada başka bölünür; oyun okunacak metni zaten düz panelde
/// verir. Sayfa bulunur (<see cref="Tiles"/>, <see cref="ScreenTextDetector"/> her örnekte), okunan satırlardan sayfanın
/// üstünde duran koyu yazılılar atılır (<see cref="Split"/>). Panelin ve tuş çubuğunun açık renkli yazısına, sayfanın
/// önündeki beyaz altyazıya dokunulmaz. Kitaba, oyuna ve metne özel bir şey yoktur. Mac/iPhone (PrintedPage.swift) ve
/// Android (PrintedPage.kt) aynı; ortak deneme dosyası testdata/frames/ocr/printed-page.json.
/// </summary>
public static class PrintedPage
{
    /// <summary>Altyazı günlüğündeki atılma nedeni.</summary>
    public const string Reason = "elde tutulan sayfanın yazısı (kitap, dergi)";
    /// <summary>Sayfa en az bu kadar karo (ekranın sekizde biri): okunacak kadar yakın tutulan kâğıt.</summary>
    internal const int MinTiles = 72;
    /// <summary>
    /// Kâğıdın tonunun çeyrekler açıklığı bundan büyükse kâğıt sahnenin ışığındadır. Düz arayüz kartının her yeri aynı
    /// tondadır (Lies of P eğitim kartı 1-7; GTA 6 kitabı 13-24).
    /// </summary>
    internal const double EvenTone = 12.0;
    /// <summary>Kitabın iki yaprağı arasında (cilt payı) en çok bu kadar sütun.</summary>
    internal const int FacingGap = 4;

    /// <summary>
    /// Karo ızgarasında (<see cref="ScreenTextDetector.Columns"/> x <see cref="ScreenTextDetector.Rows"/>) sayfanın karoları.
    /// <paramref name="surface"/>: düz kâğıt zemin karosu (PaperSurface), <paramref name="text"/>: koyu yazılı kâğıt karosu
    /// (PaperText), <paramref name="tone"/>: kâğıdın karodaki ortalama tonu. Kâğıt karolarının bileşeni ekranın kenarına
    /// değmez, en az kâğıt kartı boyunda ve doluluğunda, en az PaperCardTiles yazılı karosu var ve tonu düz değil. Her satırda
    /// bileşenin ilk karosundan sonuncusuna kadarı sayfadır (cilt payı, koyu yazı ve gölge karoları dahil). Gökyüzü, duvar ve
    /// harita kenara değer; duvar ilanı küçük, kart düzdür.
    /// </summary>
    internal static bool[] Tiles(bool[] surface, bool[] text, double[] tone)
    {
        const int columns = ScreenTextDetector.Columns, rows = ScreenTextDetector.Rows;
        var page = new bool[surface.Length];
        if (surface.Count(value => value) < MinTiles) return page;
        var written = ScreenTextDetector.Components(surface, whole: true).Where(component =>
        {
            var c = component.Cells;
            return c.Left >= 1 && c.Top >= 1 && c.Right <= columns - 2 && c.Bottom <= rows - 2
                && component.Tiles.Count(tile => text[tile]) >= ScreenTextDetector.PaperCardTiles;
        }).ToList();
        var sheets = written.Where(component =>
        {
            var c = component.Cells;
            var tones = component.Tiles.Select(tile => tone[tile]).Order().ToList();
            return c.Right - c.Left + 1 >= ScreenTextDetector.PaperCardColumns && c.Bottom - c.Top + 1 >= ScreenTextDetector.PaperCardRows
                && component.Tiles.Count >= MinTiles && component.Tiles.Count >= ScreenTextDetector.PaperCardFill * c.Area
                && tones[tones.Count * 3 / 4] - tones[tones.Count / 4] > EvenTone;
        }).ToList();
        // Karşı yaprak: gölgede kalan sayfa küçük ya da parçalı bulunur; bulunan sayfanın hemen yanındaysa o da sayfadır.
        foreach (var (a, tiles) in written)
        {
            if (!sheets.Any(sheet => a.Left <= sheet.Cells.Right + FacingGap && sheet.Cells.Left <= a.Right + FacingGap
                                     && a.Top <= sheet.Cells.Bottom && sheet.Cells.Top <= a.Bottom)) continue;
            foreach (var row in tiles.GroupBy(tile => tile / columns))
                for (var tile = row.Min(); tile <= row.Max(); tile++) page[tile] = true;
        }
        return page;
    }

    /// <summary>
    /// Bulunan sayfanın (<see cref="Tiles"/>) yetiştiği yer: yanlara sayfanın eni, yukarı ve aşağı boyunun yarısı kadar geniş.
    /// Loş ışıkta karşı yaprağın ve sayfanın gölgedeki ucunun kâğıdı karo ölçüsünde kâğıt sayılmayacak kadar koyudur
    /// (kullanıcının koyu akışında kitabın yarısı), ama yazısı yine zemininden koyudur: burada satırın rengine bakılır
    /// (<see cref="Split"/>).
    /// </summary>
    internal static ScreenTextDetector.Cells? Reach(bool[] page)
    {
        int columns = ScreenTextDetector.Columns, rows = ScreenTextDetector.Rows;
        var own = Enumerable.Range(0, page.Length).Where(tile => page[tile]).ToList();
        if (own.Count == 0) return null;
        int top = own[0] / columns, bottom = own[^1] / columns, left = own.Min(tile => tile % columns), right = own.Max(tile => tile % columns);
        int width = right - left + 1, half = (bottom - top + 1) / 2;
        return new ScreenTextDetector.Cells(Math.Max(0, left - width), Math.Max(0, top - half),
                                            Math.Min(columns - 1, right + width), Math.Min(rows - 1, bottom + half));
    }

    /// <summary>
    /// Okumanın sayfada duran satırları. <paramref name="place"/>: okunan alanın karedeki yeri, <paramref name="onPage"/>:
    /// karedeki kutu sayfanın yanında mı (<see cref="ScreenTextDetector.OnPage"/>), <paramref name="ink"/>: alana oranlı kutunun
    /// yazısı koyu mu (true), açık mı (false), belirsiz mi (null; <see cref="InkTone.PageSampler"/>). Koyu satır atılır; atılan
    /// satırın hemen üstündeki ya da altındaki belirsiz satır da (perspektifte iyice eğik satırın kutusu komşu satırlara taşar,
    /// rengi ölçülemez; <see cref="Follows"/>). Açık renkli yazı hep kalır.
    /// </summary>
    internal static (Reading Kept, IReadOnlyList<TextLine> Dropped) Split(Reading reading, TextBox place, Func<TextBox, bool> onPage,
                                                                         Func<TextBox, bool?> ink)
    {
        var on = Enumerable.Range(0, reading.Lines.Count)
            .Where(i => reading.Lines[i].Box is { } box && onPage(box.PlacedIn(place))).ToList();
        if (on.Count == 0) return (reading, []);
        var inks = on.Select(i => ink(reading.Lines[i].Box!.Value)).ToList();
        var dropped = on.Where((_, n) => inks[n] == true).ToHashSet();
        if (dropped.Count == 0) return (reading, []);
        var unsure = on.Where((_, n) => inks[n] is null).ToList();
        while (unsure.FindIndex(i => dropped.Any(k => Follows(reading.Lines[i].Box!.Value, reading.Lines[k].Box!.Value))) is >= 0 and var next)
        {
            dropped.Add(unsure[next]);
            unsure.RemoveAt(next);
        }
        return (new Reading([.. reading.Lines.Where((_, i) => !dropped.Contains(i))]), [.. dropped.Order().Select(i => reading.Lines[i])]);
    }

    /// <summary>
    /// <paramref name="box"/> öteki satırın hemen üstünde ya da altında mı: kısasının en az yarısı kadar yatay örtüşüyor,
    /// araları en çok bir satır boyu.
    /// </summary>
    private static bool Follows(TextBox box, TextBox other)
    {
        var across = Math.Min(box.Right, other.Right) - Math.Max(box.Left, other.Left);
        var gap = Math.Max(box.Top, other.Top) - Math.Min(box.Bottom, other.Bottom);
        return across >= 0.5 * Math.Min(box.Right - box.Left, other.Right - other.Left)
               && gap <= Math.Min(box.Bottom - box.Top, other.Bottom - other.Top);
    }
}
