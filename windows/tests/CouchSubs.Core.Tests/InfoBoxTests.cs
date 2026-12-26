// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;

namespace CouchSubs.Core.Tests;

/// <summary>
/// GitHub #1897 (Android beta.135, PS5, GTA 6): dükkâna girince solda çıkan koyu bilgi kutusu çevrilmiyordu. Hazır "Help"
/// alanı kutunun üst kenarında bitiyor, kutuyu bulan otomatik bulucu ekranı menü sanıp kutuyu kesik alanlara bölüyordu.
/// Örnekler ortak deneme dosyasından (core/Tests/CouchSubsCoreTests/Fixtures/info-box.json; Mac/iPhone InfoBoxTests.swift ve
/// Android InfoBoxTest.kt aynı): üç gerçek PS5 karesi (testdata/frames, kayıtlı okuma ocr/screen); öteki bütün gerçek
/// karelerde kutu yok.
/// </summary>
public class InfoBoxTests
{
    private static JsonElement Fixture() => JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("info-box.json"))).RootElement;

    private static string FramesDirectory([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "..", "testdata", "frames"));

    private static Frame Image(string name) => Jpeg.Load(Path.Combine(FramesDirectory(), name + ".jpg"));

    private static double[] Numbers(JsonElement element) => [.. element.EnumerateArray().Select(v => v.GetDouble())];

    private static string[] Strings(JsonElement element) => [.. element.EnumerateArray().Select(v => v.GetString()!)];

    private static TextBox Box(JsonElement element) => Numbers(element) is var b ? new TextBox(b[0], b[1], b[2], b[3]) : default;

    private static CropRegion Region(JsonElement element) => Numbers(element) is var r ? new CropRegion(r[1], r[3], r[0], r[2]) : new();

    private static List<JsonElement> Shown() => [.. Fixture().GetProperty("frames").EnumerateArray()];

    /// <summary>Dedektörün o karede önerdiği alanlar ve kayıtlı okumaları.</summary>
    private static List<(WatchedArea Area, Reading Reading)> Recorded(string name)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(FramesDirectory(), "ocr", "screen", name + ".json")));
        return [.. fixture.RootElement.GetProperty("areas").EnumerateArray().Select(area =>
        {
            var id = area.GetProperty("id").GetString()!;
            var lines = area.GetProperty("lines").EnumerateArray().Select(line => new TextLine(line.GetProperty("text").GetString()!,
                Box(line.GetProperty("box")), line.TryGetProperty("confidence", out var confidence) ? confidence.GetDouble() : null,
                line.TryGetProperty("words", out var words)
                    ? [.. words.EnumerateArray().Select(word => new TextWord(word.GetProperty("text").GetString()!, Box(word.GetProperty("box"))))]
                    : null)).ToList();
            return (new WatchedArea(id, "Auto", Region(area.GetProperty("region"))) { Auto = !InfoBox.IsBox(id) }, new Reading(lines));
        })];
    }

    /// <summary>
    /// Kutu üç karede yerinde bulunur; öteki bütün gerçek karelerde (konuşma, telefon, harita, menü, görev kartı, eski ipucu,
    /// başka oyunlar) bulunmaz.
    /// </summary>
    [Fact]
    public void BoxIsFoundOnlyWhereItIs()
    {
        var tolerance = Fixture().GetProperty("tolerance").GetDouble();
        var boxes = Shown().ToDictionary(item => item.GetProperty("frame").GetString()!, item => Numbers(item.GetProperty("box")));
        var paths = Directory.GetFiles(FramesDirectory(), "*.jpg").Order().ToList();
        Assert.True(paths.Count > 70);
        foreach (var name in paths.Select(path => Path.GetFileNameWithoutExtension(path)!))
        {
            var found = InfoBox.Find(Image(name));
            if (!boxes.TryGetValue(name, out var want))
            {
                Assert.True(found is null, $"{name}: {found}");
                continue;
            }
            Assert.True(found is not null, name);
            double[] got = [found!.Value.Left, found.Value.Top, found.Value.Right, found.Value.Bottom];
            for (var i = 0; i < 4; i++) Assert.True(Math.Abs(got[i] - want[i]) <= tolerance, $"{name}: {found}");
        }
    }

    /// <summary>
    /// Kutunun bütün yazısı tek grupta, simgesi harf olmadan, Türkçesi kutunun içinde İngilizcesinin yerine çizilir; türü
    /// yardımdır.
    /// </summary>
    [Fact]
    public void WholeParagraphIsCoveredInsideTheBox()
    {
        foreach (var shown in Shown())
        {
            var name = shown.GetProperty("frame").GetString()!;
            var image = Image(name);
            var (area, reading) = Recorded(name).First(item => InfoBox.IsBox(item.Area.Id));
            Assert.Equal(ScreenTextKind.Help, ScreenTextKinds.Of(area));
            Assert.True(ScreenTextKinds.Reads(area, kind => kind == ScreenTextKind.Help));
            Assert.False(ScreenTextKinds.Reads(area, kind => kind != ScreenTextKind.Help));
            var made = RegionWatcher.MakeCandidate(reading, area.Region, RegionCropper.Crop(image, area.Region), styled: true,
                kind: ScreenTextKinds.Of(area), screen: image, beside: false, infoBox: true);
            var texts = Strings(shown.GetProperty("texts"));
            Assert.Equal(texts, made.Paragraphs);
            var block = Assert.Single(made.Blocks!);
            Assert.Equal(shown.GetProperty("rows").GetInt32(), block.Rows);
            Assert.NotNull(block.Paint);
            Assert.Equal(PaintMode.Cover, block.Paint!.Mode);
            var cover = block.Paint.Cover;
            Assert.True(cover.Left >= area.Region.Left - 0.002 && cover.Top >= area.Region.Top - 0.002
                && cover.Right <= area.Region.Right + 0.002 && cover.Bottom <= area.Region.Bottom + 0.002, $"{name}: {cover}");
            Assert.Equal(texts.Sum(text => text.Count(c => c == ButtonIcons.Marker)), made.Icons?.Sum(list => list.Count) ?? 0);
        }
    }

    /// <summary>
    /// Kitap sayfası kuralları (<see cref="PrintedPage"/>, #1385) kutuya dokunmaz: dükkânda basılı sayfa bulunmaz; bulunsa da
    /// kutunun açık yazısı sayfanın koyu yazısı sayılıp atılmaz.
    /// </summary>
    [Fact]
    public void PrintedPageRulesKeepTheBox()
    {
        foreach (var name in Shown().Select(item => item.GetProperty("frame").GetString()!))
        {
            var image = Image(name);
            var (area, reading) = Recorded(name).First(item => InfoBox.IsBox(item.Area.Id));
            var place = new TextBox(area.Region.Left, area.Region.Top, area.Region.Right, area.Region.Bottom);
            var detector = new ScreenTextDetector();
            for (var i = 0; i < 12; i++)
            {
                detector.Sample(image, 1000 + (i * ScreenTextDetector.SampleIntervalMs), []);
                Assert.False(detector.OnPage(place), name);
            }
            var ink = InkTone.PageSampler(RegionCropper.Crop(image, area.Region));
            Assert.Empty(PrintedPage.Split(reading, place, _ => true, ink).Dropped);
        }
    }

    /// <summary>Kutu ekrandayken öteki otomatik alanlardan ne kutunun satırları ne de dükkânın tabelaları çevrilir.</summary>
    [Fact]
    public void SignsAndRepeatedLinesAreNotTranslated()
    {
        foreach (var shown in Shown())
            foreach (var (area, reading) in Recorded(shown.GetProperty("frame").GetString()!).Where(item => !InfoBox.IsBox(item.Area.Id)))
            {
                Assert.Empty(InfoBox.Outside(reading, area.Region, Region(shown.GetProperty("box"))).Lines);
                Assert.Equal(reading.Lines.Count, InfoBox.Outside(reading, area.Region, null).Lines.Count);
            }
        var outside = Fixture().GetProperty("outside");
        foreach (var line in outside.GetProperty("lines").EnumerateArray())
        {
            double x = line.GetProperty("x").GetDouble(), y = line.GetProperty("y").GetDouble();
            var text = line.GetProperty("text").GetString()!;
            var reading = new Reading([new TextLine(text, new TextBox(x - 0.03, y - 0.01, x + 0.03, y + 0.01))]);
            var kept = InfoBox.Outside(reading, new CropRegion(0, 1, 0, 1), Region(outside.GetProperty("box"))).Lines.Count > 0;
            Assert.True(kept == line.GetProperty("kept").GetBoolean(), text);
        }
    }

    /// <summary>Kutu varken onunla kesişen hazır yardım alanı okunmaz, mesaj alanı okunur; kutu kullanıcının alanı sayılmaz.</summary>
    [Fact]
    public void HelpPresetYieldsToTheBox()
    {
        var box = new WatchedArea(InfoBox.AreaId, InfoBox.AreaName, Region(Fixture().GetProperty("outside").GetProperty("box")));
        IReadOnlyList<WatchedArea> presets = GameAreaPresets.Areas("GTA 6");
        Assert.Equal([InfoBox.AreaId, GameAreaPresets.PhoneId], RegionWatcher.YieldingPresets([box, .. presets]).Select(area => area.Id));
        Assert.Equal(presets.Select(area => area.Id), RegionWatcher.YieldingPresets(presets).Select(area => area.Id));
        Assert.False(RegionWatcher.IsOwnArea(box));
    }

    /// <summary>
    /// Dedektör: kutu iki örnekte önerilir; dükkânın tabelaları menü sayılmaz, açık menü kutu belirince kapanır; kutu
    /// kalkınca alan da kalkar.
    /// </summary>
    [Fact]
    public void DetectorOffersTheBoxAndClosesTheMenu()
    {
        var menu = Image("gta6-menu-gorevler");
        foreach (var name in Shown().Select(item => item.GetProperty("frame").GetString()!))
        {
            var image = Image(name);
            var detector = new ScreenTextDetector();
            var lines = new List<string>();
            detector.OnLog = lines.Add;
            long time = 1000;
            void Sample(Frame frame, int count)
            {
                for (var i = 0; i < count; i++, time += ScreenTextDetector.SampleIntervalMs) detector.Sample(frame, time, [], new CropRegion());
            }
            Sample(menu, 12);
            Assert.True(detector.InMenu);
            Sample(image, 2);
            Assert.Equal(InfoBox.AreaId, detector.Areas.FirstOrDefault()?.Id);
            Assert.False(detector.InMenu, name);
            Sample(image, 20);
            Assert.Single(detector.Areas, area => InfoBox.IsBox(area.Id));
            Assert.DoesNotContain(detector.Areas, area => area.Menu);
            Sample(menu, 9);
            Assert.DoesNotContain(detector.Areas, area => InfoBox.IsBox(area.Id));
            Assert.Equal(2, lines.Count(line => line.StartsWith("bilgi kutusu", StringComparison.Ordinal)));
            // Kutu ekrandayken açılan gerçek menü yine menüdür.
            Sample(menu, 12);
            Assert.True(detector.InMenu, name);
        }
        // Kutunun yeri kullanıcının kendi ek alanının içindeyse kendi alanı olmaz.
        var own = new ScreenTextDetector();
        var garage = Image("gta6-1897-ipucu-garaj");
        for (var i = 0; i < 6; i++) own.Sample(garage, 1000 + (i * ScreenTextDetector.SampleIntervalMs), [new CropRegion(0.2, 0.5, 0, 0.3)]);
        Assert.DoesNotContain(own.Areas, area => InfoBox.IsBox(area.Id));
    }

    [Fact]
    public void TrackTable()
    {
        foreach (var item in Fixture().GetProperty("track").EnumerateArray())
        {
            var track = new InfoBox.Track();
            foreach (var (step, open) in item.GetProperty("steps").EnumerateArray().Zip(item.GetProperty("open").EnumerateArray()))
            {
                TextBox? found = step[1].ValueKind == JsonValueKind.Null ? null : new TextBox(0.0167, 0.2667, step[1].GetDouble(), step[2].GetDouble());
                double? want = open.ValueKind == JsonValueKind.Null ? null : open.GetDouble();
                Assert.Equal(want, track.Next(found, step[0].GetInt64())?.Right);
            }
        }
    }

    [Fact]
    public void GlyphsAndParagraphs()
    {
        var fixture = Fixture();
        foreach (var text in Strings(fixture.GetProperty("glyphs").GetProperty("yes"))) Assert.True(InfoBox.IsGlyph(text), text);
        foreach (var text in Strings(fixture.GetProperty("glyphs").GetProperty("no"))) Assert.False(InfoBox.IsGlyph(text), text);
        foreach (var item in fixture.GetProperty("paragraphs").EnumerateArray())
        {
            var lines = Strings(item.GetProperty("lines")).Select(text => new TextLine(text,
                Icons: [.. text.Where(c => c == ButtonIcons.Marker).Select(_ => new IconSlot(new TextBox(0, 0, 0.1, 0.1), ""))])).ToList();
            var (texts, icons) = InfoBox.Paragraphs(lines);
            Assert.Equal(Strings(item.GetProperty("texts")), texts);
            Assert.Equal(texts.Select(text => text.Count(c => c == ButtonIcons.Marker)), icons.Select(list => list.Count));
        }
    }
}
