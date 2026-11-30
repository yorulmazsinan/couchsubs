// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Sinan Bey: #1300/#1320'den beri menü, görev kartı ve istem Türkçesi yanına ya da ikiz kutuya yazılıyordu; yer her okumada
/// boş alana göre yeniden seçildiği için ekranda kararlı durmuyordu. Varsayılan yine yerinde örtme: Türkçe özgün yazının
/// kendi dikdörtgenine, o kutunun ölçülen zemin renginde çizilir; simge ve kişi resmi örtülmez. Yanına yazma yalnız
/// "Menülerde Türkçeyi yanına yaz" açıkken (RegionWatcher.WritesBeside). Gerçek GTA 6 menü/görev kartı kareleri
/// (testdata/frames, kayıtlı okumalar ocr/screen). Mac/iPhone (CoverInPlaceTests.swift) ve Android (CoverInPlaceTest.kt) aynı.
/// </summary>
public class CoverInPlaceTests
{
    private static string Directory([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "..", "testdata", "frames"));

    private static TextBox Box(JsonElement element)
    {
        var b = element.EnumerateArray().Select(v => v.GetDouble()).ToArray();
        return new TextBox(b[0], b[1], b[2], b[3]);
    }

    private sealed record Shot(string Id, Frame Image, List<TextBox> Clear, List<(CropRegion Region, Reading Reading, bool Menu)> Areas);

    private static List<Shot> Shots()
    {
        var directory = Directory();
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "frames.json")));
        var shots = new List<Shot>();
        foreach (var frame in manifest.RootElement.GetProperty("frames").EnumerateArray())
        {
            if (!frame.TryGetProperty("screen", out var screen)) continue;
            var id = frame.GetProperty("id").GetString()!;
            using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "ocr", "screen", id + ".json")));
            var clear = screen.TryGetProperty("clear", out var zones) ? zones.EnumerateArray().Select(Box).ToList() : [];
            var areas = new List<(CropRegion, Reading, bool)>();
            foreach (var area in fixture.RootElement.GetProperty("areas").EnumerateArray())
            {
                var lines = area.GetProperty("lines").EnumerateArray().Select(line => new TextLine(line.GetProperty("text").GetString()!,
                    line.TryGetProperty("box", out var box) ? Box(box) : null,
                    line.TryGetProperty("confidence", out var confidence) ? confidence.GetDouble() : null,
                    line.TryGetProperty("words", out var words)
                        ? [.. words.EnumerateArray().Select(word => new TextWord(word.GetProperty("text").GetString()!, Box(word.GetProperty("box"))))]
                        : null)).ToList();
                if (lines.Count == 0) continue;
                var r = area.GetProperty("region").EnumerateArray().Select(v => v.GetDouble()).ToArray();
                areas.Add((new CropRegion(r[1], r[3], r[0], r[2]), new Reading(lines),
                           area.TryGetProperty("menu", out var menu) && menu.GetBoolean()));
            }
            shots.Add(new Shot(id, Jpeg.Load(Path.Combine(directory, frame.GetProperty("file").GetString()!)), clear, areas));
        }
        return shots;
    }

    private static List<RegionWatcher.Block> Blocks(Shot shot, bool beside) =>
        [.. shot.Areas.SelectMany(area => RegionWatcher.MakeCandidate(area.Reading, area.Region, RegionCropper.Crop(shot.Image, area.Region),
            auto: true, menu: area.Menu, styled: true, kind: area.Menu ? ScreenTextKind.Menu : null, screen: shot.Image,
            beside: beside).Blocks ?? [])];

    private static bool Intersects(TextBox a, TextBox b) =>
        Math.Min(a.Right, b.Right) > Math.Max(a.Left, b.Left) + 1.0 / 1920 && Math.Min(a.Bottom, b.Bottom) > Math.Max(a.Top, b.Top) + 1.0 / 1080;

    [Fact]
    public void MenusCardsAndPromptsAreCoveredInPlaceByDefault()
    {
        var shots = Shots();
        Assert.Equal(3, shots.Count);
        foreach (var shot in shots)
        {
            var first = Blocks(shot, false);
            var second = Blocks(shot, false);
            Assert.Equal(first.Select(block => block.Paint), second.Select(block => block.Paint));
            var painted = 0;
            foreach (var block in first)
            {
                if (block.Paint is not { } paint) continue;
                painted++;
                Assert.Equal(PaintMode.Cover, paint.Mode);
                Assert.Null(paint.Twin);
                Assert.Null(paint.Spot);
                Assert.StartsWith("#", paint.Background);
                var line = Math.Max(1e-6, block.LineHeight);
                Assert.True(Math.Abs(paint.Cover.Top - block.Box.Top) / line <= 0.5, shot.Id);
                Assert.True(Math.Abs(paint.Cover.Bottom - block.Box.Bottom) / line <= 0.5, shot.Id);
                foreach (var zone in shot.Clear) Assert.False(Intersects(paint.Cover, zone), $"{shot.Id}: {zone}");
            }
            Assert.True(painted > 3, shot.Id);
        }
    }

    /// <summary>
    /// #1391 (beta.109, Windows): GTA 6 haritası menü sayılmayınca "Screen text" alanı menü türü almıyor, her grubun türü
    /// yazısından çıkıyordu; kartın kısa etiketleri ("MEDIUM", "TAKE VALUE", sekmeler) Other sayılıp yanına, başlık ve
    /// açıklama yerinde örtülüyordu (günlükte aynı okumada "örtü … yan …"). Yanına yazma kapalıyken okumada arayüz yazısı
    /// varsa aynı okumanın bütün grupları yerinde örtülür; bir okumada örtü ile yan karışmaz. Aynı gerçek kareler, alan menü
    /// bilgisi olmadan.
    /// </summary>
    [Fact]
    public void MapCardIsNotMixedWhenAreaIsNotAMenu()
    {
        var covered = 0;
        foreach (var shot in Shots())
            foreach (var area in shot.Areas)
            {
                var blocks = (RegionWatcher.MakeCandidate(area.Reading, area.Region, RegionCropper.Crop(shot.Image, area.Region),
                    auto: true, menu: false, styled: true, kind: null, screen: shot.Image, beside: false).Blocks ?? [])
                    .Where(block => block.Paint is not null).ToList();
                var modes = blocks.Select(block => block.Paint!.Mode).Distinct().ToList();
                Assert.True(modes.Count <= 1, $"{shot.Id}: {string.Join(", ", blocks.Select(block => block.Paint!.Mode))}");
                if (blocks.Count > 1 && modes.SequenceEqual([PaintMode.Cover])) covered++;
            }
        // Kartlı okumalar (başlık, açıklama, ayrıntı; görev listesi) yerinde örtülür.
        Assert.True(covered >= 3, covered.ToString());
    }

    /// <summary>
    /// #1391 (beta.109 fotoğraf 2 ve 4): kartın solundaki işaretin uzaklığı ("1.13 km") açıklamanın bir satırıyla aynı boyda
    /// ve hizada okununca o satıra katılıyordu; çeviriye "1,13 km kulübü" diye giriyor, örtü kartın dışına, işaretin üstüne
    /// taşıyor, açıklama bölünüyordu. Gerçek harita kartı karesi; "4 ft" yazısının kutusu açıklamanın son satırıyla aynı boyda.
    /// </summary>
    [Fact]
    public void DistanceBesideCardDoesNotJoinTheDescription()
    {
        var shot = Shots().Single(shot => shot.Id == "gta6-harita-kart");
        var area = shot.Areas[0];
        var row = area.Reading.Lines.Single(line => line.Text == "summer wear.").Box!.Value;
        var lines = area.Reading.Lines.Select(line => line.Text == "4 ft"
            ? line with { Box = new TextBox(line.Box!.Value.Left, row.Top, line.Box.Value.Right, row.Bottom), Words = null }
            : line).ToList();
        var made = RegionWatcher.MakeCandidate(new Reading(lines), area.Region, RegionCropper.Crop(shot.Image, area.Region),
            auto: true, menu: area.Menu, styled: true, kind: area.Menu ? ScreenTextKind.Menu : null, screen: shot.Image, beside: false);
        Assert.DoesNotContain(made.Paragraphs, paragraph => paragraph.Contains("ft"));
        Assert.Contains(made.Paragraphs, paragraph => paragraph.Contains("summer wear."));
        // Kartın sol kenarı (başlığın ve açıklamanın solu) alanın %13'ünde; örtü onun solundaki işarete taşımaz.
        var cardLeft = area.Region.Left + 0.12 * (area.Region.Right - area.Region.Left);
        foreach (var block in made.Blocks ?? [])
            if (block.Paint is { } paint) Assert.True(paint.Cover.Left >= cardLeft, $"{paint.Cover.Left} < {cardLeft}");
    }

    /// <summary>
    /// #1391 (beta.115, Windows): yazı tanıma işaretin uzaklığını kartın satırıyla tek satır okuyordu ("1.00km Vicki wants…",
    /// "km When ready, pack up and"; rakamı okunamayan "km" de). Satır haritaya uzanıyor, açıklamanın örtüsü kartın 38×7'lik
    /// yerine 64×10 çiziliyor, Türkçesi kartın solunda haritanın üstünde görünüyordu. Aynı gerçek kart karesi; "4 ft" kartın
    /// satırına yazı tanımanın tek satırı olarak katılmış (sözcük kutularıyla).
    /// </summary>
    [Theory]
    [InlineData("4", "ft")]
    [InlineData(null, "km")]
    [InlineData(null, "rn")]
    public void DistanceReadIntoTheCardLineIsCutOff(string? number, string unit)
    {
        var shot = Shots().Single(shot => shot.Id == "gta6-harita-kart");
        var area = shot.Areas[0];
        var label = area.Reading.Lines.Single(line => line.Text == "4 ft").Box!.Value;
        var row = area.Reading.Lines.Single(line => line.Text == "summer wear.").Box!.Value;
        var mid = (label.Left + label.Right) / 2;
        List<TextWord> words = number is null
            ? [new(unit, new TextBox(label.Left, row.Top, label.Right, row.Bottom))]
            : [new(number, new TextBox(label.Left, row.Top, mid - 0.01, row.Bottom)), new(unit, new TextBox(mid, row.Top, label.Right, row.Bottom))];
        var split = row.Left + 0.45 * (row.Right - row.Left);
        words.Add(new("summer", new TextBox(row.Left, row.Top, split, row.Bottom)));
        words.Add(new("wear.", new TextBox(split + 0.02, row.Top, row.Right, row.Bottom)));
        var merged = new TextLine(string.Join(' ', words.Select(word => word.Text)), new TextBox(label.Left, row.Top, row.Right, row.Bottom),
                                  0.9, words);
        var lines = area.Reading.Lines.Where(line => line.Text is not "4 ft" and not "summer wear.").Append(merged)
            .OrderBy(line => line.Box!.Value.Top).ToList();
        var made = RegionWatcher.MakeCandidate(new Reading(lines), area.Region, RegionCropper.Crop(shot.Image, area.Region),
            auto: true, menu: area.Menu, styled: true, kind: area.Menu ? ScreenTextKind.Menu : null, screen: shot.Image, beside: false);
        Assert.DoesNotContain(made.Paragraphs, paragraph => paragraph.Split(' ').Contains(unit));
        Assert.Contains(made.Paragraphs, paragraph => paragraph.Contains("summer wear."));
        var cardLeft = area.Region.Left + 0.12 * (area.Region.Right - area.Region.Left);
        foreach (var block in made.Blocks ?? [])
            if (block.Paint is { } paint) Assert.True(paint.Cover.Left >= cardLeft, $"{paint.Cover.Left} < {cardLeft}");
    }

    [Fact]
    public void EdgeDistanceIsCutOnlyWhenItStandsApart()
    {
        static TextWord W(string text, double left, double right) => new(text, new TextBox(left, 0.5, right, 0.55));
        static TextLine L(params TextWord[] words) =>
            new(string.Join(' ', words.Select(w => w.Text)), words.Select(w => w.Box).Aggregate((a, b) => a.Union(b)), 0.9, words);
        // Uzak duran uzaklık (başta ya da sonda) atılır, kutu kalan sözcüklerindir.
        var cut = RegionWatcher.WithoutEdgeDistance(L(W("1.00km", 0.1, 0.16), W("Vicki", 0.3, 0.36), W("wants", 0.37, 0.43)), 16.0 / 9);
        Assert.Equal("Vicki wants", cut.Text);
        Assert.Equal(0.3, cut.Box!.Value.Left, 6);
        Assert.Equal("Kolt use", RegionWatcher.WithoutEdgeDistance(
            L(W("Kolt", 0.3, 0.35), W("use", 0.36, 0.4), W("1.29", 0.6, 0.64), W("km", 0.645, 0.67)), 16.0 / 9).Text);
        // Cümlenin içindeki ya da bitişik birim atılmaz ("5 m away", "km" sözcük aralığında).
        var near = L(W("5", 0.3, 0.31), W("m", 0.315, 0.33), W("away", 0.335, 0.38));
        Assert.Same(near, RegionWatcher.WithoutEdgeDistance(near, 16.0 / 9));
        var unit = L(W("km", 0.28, 0.3), W("left", 0.305, 0.35));
        Assert.Same(unit, RegionWatcher.WithoutEdgeDistance(unit, 16.0 / 9));
    }

    [Fact]
    public void ReadWithUiTextCoversItsLabelsToo()
    {
        Assert.Equal([null, null], RegionWatcher.InPlaceKinds([ScreenTextKind.Mission, ScreenTextKind.Other], false));
        Assert.Equal([ScreenTextKind.Other, ScreenTextKind.Other],
                     RegionWatcher.InPlaceKinds([ScreenTextKind.Other, ScreenTextKind.Other], false));
        Assert.Equal([ScreenTextKind.Mission, ScreenTextKind.Other],
                     RegionWatcher.InPlaceKinds([ScreenTextKind.Mission, ScreenTextKind.Other], true));
    }

    /// <summary>
    /// #1391: satırın saklı kipi yan iken yeni ölçüm onu yerinde örtüyorsa (yanına yazma kapalı) örtü kazanır; önceden eski
    /// yan geri taşınıyordu, aynı satır başka alanda da ("Help: 1 satırın çizim kipi korundu", sonra "yan") yanına çiziliyordu.
    /// </summary>
    [Fact]
    public void CoverInPlaceWinsOverRememberedBeside()
    {
        var box = new TextBox(0.4, 0.5, 0.5, 0.53);
        var beside = new TextPaint("#203040", 0.03, box) { Mode = PaintMode.Beside, Spot = new TextBox(0.51, 0.5, 0.6, 0.53) };
        var cover = new TextPaint("#203040", 0.03, box);
        RegionWatcher.Block Block(TextPaint paint) => new(0, 1, box, 0.03, null, null) { Paint = paint };
        var memory = new Dictionary<string, RegionWatcher.RowPaint>();
        RegionWatcher.SteadyPaints([Block(beside)], ["MEDIUM"], memory, false, inPlace: true);
        var now = RegionWatcher.SteadyPaints([Block(cover)], ["MEDIUM"], memory, false, inPlace: true);
        Assert.Equal(PaintMode.Cover, now[0].Paint!.Mode);
        var again = RegionWatcher.SteadyPaints([Block(beside)], ["MEDIUM"], memory, false, inPlace: true);
        Assert.Equal(PaintMode.Cover, again[0].Paint!.Mode);
        // Yanına yazma açıkken eski davranış: saklı yan korunur.
        var open = new Dictionary<string, RegionWatcher.RowPaint>();
        RegionWatcher.SteadyPaints([Block(beside)], ["MEDIUM"], open, false);
        Assert.Equal(PaintMode.Beside, RegionWatcher.SteadyPaints([Block(cover)], ["MEDIUM"], open, false)[0].Paint!.Mode);
    }

    [Fact]
    public void BesideStaysAvailableAsAnOption() =>
        Assert.Contains(Shots().SelectMany(shot => Blocks(shot, true)), block => block.Paint is { } paint && paint.Mode != PaintMode.Cover);

    [Fact]
    public void OnlyUiKindsAreCoveredScenesKeepTheirKind()
    {
        Assert.Null(RegionWatcher.InPlaceKind(ScreenTextKind.Menu, false));
        Assert.Null(RegionWatcher.InPlaceKind(ScreenTextKind.Mission, false));
        Assert.Null(RegionWatcher.InPlaceKind(ScreenTextKind.Help, false));
        Assert.Equal(ScreenTextKind.Other, RegionWatcher.InPlaceKind(ScreenTextKind.Other, false));
        Assert.Equal(ScreenTextKind.Menu, RegionWatcher.InPlaceKind(ScreenTextKind.Menu, true));
        var twin = new TextPaint("#203040", 0.03, new TextBox(0.1, 0.1, 0.3, 0.13))
        {
            Mode = PaintMode.Twin, Twin = new TextBox(0.4, 0.1, 0.6, 0.2), Spot = new TextBox(0.41, 0.11, 0.59, 0.14),
        };
        var covered = RegionWatcher.CoveredInPlace(twin);
        Assert.Equal(PaintMode.Cover, covered.Mode);
        Assert.Equal(twin.Cover, covered.Cover);
        Assert.Equal("#203040", covered.Background);
        Assert.Null(covered.Twin);
        Assert.Null(covered.Spot);
    }
}
