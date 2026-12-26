// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.CompilerServices;
using System.Text.Json;

namespace CouchSubs.Core.Tests;

/// <summary>
/// #1385 (Android, Xbox, GTA 6 "PASSION B.C." kitabı): elde tutulan kitabın sayfası telefon sanılıyor, sayfanın yazısı okuma
/// panelindeki aynı metinle üst üste çevriliyor, panel kaydırılınca çeviriler geç geliyordu. Gerçek kareler ve beklenenler
/// testdata/frames/ocr/printed-page.json; Mac/iPhone (PrintedPageTests.swift) ve Android (PrintedPageTest.kt) aynı dosyayı
/// okur.
/// </summary>
public class PrintedPageTests
{
    private static string Directory([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "..", "testdata", "frames"));

    private static readonly JsonElement Fixture = Json("ocr/printed-page.json");

    private static JsonElement Json(string path) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Directory(), path))).RootElement;

    private static double[] Values(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetDouble())];

    private static List<string> Texts(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetString()!)];

    private static TextBox Box(double[] v) => new(v[0], v[1], v[2], v[3]);

    private static CropRegion Region(double[] v) => new(v[1], v[3], v[0], v[2]);

    private static Reading ReadingOf(JsonElement lines) => new([.. lines.EnumerateArray().Select(line => new TextLine(
        line.GetProperty("text").GetString()!,
        line.TryGetProperty("box", out var box) ? Box(Values(box)) : null,
        line.TryGetProperty("confidence", out var confidence) ? confidence.GetDouble() : null,
        line.TryGetProperty("words", out var words)
            ? [.. words.EnumerateArray().Select(word => new TextWord(word.GetProperty("text").GetString()!, Box(Values(word.GetProperty("box")))))]
            : null))]);

    /// <summary>Kare; <paramref name="gamma"/> 1 değilse her kanal 255 * (v / 255)^gamma (koyu akış).</summary>
    private static Frame Image(string file, double gamma = 1)
    {
        var frame = Jpeg.Load(Path.Combine(Directory(), file));
        if (gamma == 1) return frame;
        var table = Enumerable.Range(0, 256).Select(v => (byte)Math.Round(255 * Math.Pow(v / 255.0, gamma), MidpointRounding.AwayFromZero)).ToArray();
        for (var i = 0; i < frame.Pixels.Length; i++)
            if (i % 4 != 3) frame.Pixels[i] = table[frame.Pixels[i]];
        return frame;
    }

    private static ScreenTextDetector Detect(Frame frame)
    {
        var detector = new ScreenTextDetector();
        var subtitle = Region(Values(Fixture.GetProperty("subtitle")));
        for (var step = 0; step < Fixture.GetProperty("samples").GetInt32(); step++)
            detector.Sample(frame, 1_000 + step * ScreenTextDetector.SampleIntervalMs, [], subtitle);
        return detector;
    }

    private static double[] Gammas => Values(Fixture.GetProperty("gammas"));

    private static string Describe(IEnumerable<WatchedArea> areas) => string.Join(" ", areas.Select(area =>
        FormattableString.Invariant($"[{area.Region.Left:0.000} {area.Region.Top:0.000} {area.Region.Right:0.000} {area.Region.Bottom:0.000}]")));

    private static void AssertNone(List<string> failures) => Assert.True(failures.Count == 0, string.Join("\n", failures));

    /// <summary>Sayfa bulunur, alan olmaz; panel alan olur; ekran kâğıt kartı, sayfa telefon sayılmaz.</summary>
    [Fact]
    public void BookPageIsFoundAndLeavesOnlyThePanel()
    {
        var failures = new List<string>();
        foreach (var book in Fixture.GetProperty("books").EnumerateArray())
            foreach (var gamma in Gammas)
            {
                var file = book.GetProperty("file").GetString()!;
                var name = FormattableString.Invariant($"{file} gama {gamma}");
                var frame = Image(file, gamma);
                var detector = Detect(frame);
                var areas = detector.Areas;
                foreach (var item in book.GetProperty("onPage").EnumerateObject())
                {
                    var b = Values(item.Value);
                    if (!detector.OnPage(Box(b))) failures.Add($"{name}: \"{item.Name}\" sayfada değil");
                    double x = (b[0] + b[2]) / 2, y = (b[1] + b[3]) / 2;
                    if (areas.Any(a => x > a.Region.Left && x < a.Region.Right && y > a.Region.Top && y < a.Region.Bottom))
                        failures.Add($"{name}: \"{item.Name}\" bir alanda: {Describe(areas)}");
                }
                foreach (var item in book.GetProperty("covered").EnumerateObject())
                {
                    var b = Values(item.Value);
                    if (!areas.Any(a => a.Region.Left <= b[0] + 0.005 && a.Region.Top <= b[1] + 0.005
                                        && a.Region.Right >= b[2] - 0.005 && a.Region.Bottom >= b[3] - 0.005))
                        failures.Add($"{name}: \"{item.Name}\" hiçbir alanda değil: {Describe(areas)}");
                }
                if (book.TryGetProperty("menu", out var menu) && menu.GetBoolean() != detector.InMenu) failures.Add($"{name}: menü {detector.InMenu}");
                if (detector.PaperCardSeen) failures.Add($"{name}: kâğıt kartı");
                if (GamePhoneGeometry.Locate(frame) is { } pose && GamePhoneTracker.Plausible(pose, frame)) failures.Add($"{name}: telefon");
            }
        AssertNone(failures);
    }

    /// <summary>Elde tutulan kitap karanlıkta ve titrerken de telefon sayılmaz (kenarları ve ortadaki cilt payı kasaya benziyor).</summary>
    [Fact]
    public void BookIsNeverAPhone()
    {
        var failures = new List<string>();
        var phone = Fixture.GetProperty("phone");
        var shifts = Values(phone.GetProperty("shifts"));
        foreach (var book in Fixture.GetProperty("books").EnumerateArray())
            foreach (var transform in Texts(phone.GetProperty("transforms")))
            {
                var file = book.GetProperty("file").GetString()!;
                var frame = GamePhoneFirstSightingTests.Transform(Image(file), transform);
                foreach (var dx in shifts)
                    foreach (var dy in shifts)
                        if (GamePhoneGeometry.Locate(GamePhoneFirstSightingTests.Shift(frame, dx, dy)) is not null)
                            failures.Add(FormattableString.Invariant($"{file} {transform} {dx} {dy}"));
            }
        AssertNone(failures);
    }

    [Fact]
    public void OtherFramesHaveNoPage()
    {
        var failures = new List<string>();
        foreach (var file in Texts(Fixture.GetProperty("noPage")))
            foreach (var gamma in Gammas)
            {
                var detector = Detect(Image(file, gamma));
                var tiles = Enumerable.Range(0, ScreenTextDetector.Columns * ScreenTextDetector.Rows).Count(tile =>
                {
                    double x = tile % ScreenTextDetector.Columns, y = tile / ScreenTextDetector.Columns;
                    return detector.OnPage(new TextBox(x / ScreenTextDetector.Columns, y / ScreenTextDetector.Rows,
                                                       (x + 1) / ScreenTextDetector.Columns, (y + 1) / ScreenTextDetector.Rows));
                });
                if (tiles > 0) failures.Add(FormattableString.Invariant($"{file} gama {gamma}: {tiles} sayfa karosu"));
            }
        AssertNone(failures);
    }

    private static IEnumerable<string> PageLines(JsonElement recorded) => recorded.GetProperty("lines").EnumerateArray()
        .Where(line => line.TryGetProperty("page", out var page) && page.GetBoolean()).Select(line => line.GetProperty("text").GetString()!);

    /// <summary>Kayıtlı okumalarda sayfanın satırları tam olarak atılanlar; panelin ve tuş çubuğunun satırları kalır.</summary>
    [Fact]
    public void RecordedPageLinesMatchPixels()
    {
        foreach (var file in Fixture.GetProperty("books").EnumerateArray().Select(book => book.GetProperty("file").GetString()!))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            JsonElement subtitles = Json($"ocr/{id}.json"), whole = Json($"ocr/screen/{id}.json");
            foreach (var gamma in Gammas)
            {
                var frame = Image(file, gamma);
                var detector = Detect(frame);
                List<string> Dropped(JsonElement lines, double[] place) =>
                    [.. PrintedPage.Split(ReadingOf(lines), Box(place), detector.OnPage, InkTone.PageSampler(RegionCropper.Crop(frame, Region(place))))
                        .Dropped.Select(line => line.Text)];
                Assert.Equal(PageLines(subtitles), Dropped(subtitles.GetProperty("lines"), Values(subtitles.GetProperty("region"))));
                Assert.Equal(PageLines(whole), Dropped(whole.GetProperty("lines"), [0, 0, 1, 1]));
            }
        }
    }

    /// <summary>Sayfanın önündeki açık renkli yazı kalır; koyu yazılı satırın hemen altındaki belirsiz satır da sayfanındır.</summary>
    [Fact]
    public void LightTextOverThePageStays()
    {
        string[] texts = ["koyu bir", "koyu iki", "belirsiz", "açık"];
        List<TextLine> lines = [.. texts.Select((text, i) => new TextLine(text, new TextBox(0.1, 0.1 * i, 0.5, (0.1 * i) + 0.05)))];
        static bool? Ink(TextBox box) => (int)Math.Round(box.Top * 10) switch { 0 or 1 => true, 2 => null, _ => false };
        var place = new TextBox(0, 0, 1, 1);
        var (kept, dropped) = PrintedPage.Split(new Reading(lines), place, _ => true, Ink);
        Assert.Equal(["koyu bir", "koyu iki", "belirsiz"], dropped.Select(line => line.Text));
        Assert.Equal(["açık"], kept.Lines.Select(line => line.Text));
        Assert.Empty(PrintedPage.Split(new Reading([.. lines.Skip(2)]), place, _ => true, Ink).Dropped);
        Assert.Empty(PrintedPage.Split(new Reading(lines), place, _ => false, Ink).Dropped);
    }

    [Fact]
    public void FadedEdgeLines()
    {
        foreach (var faded in Fixture.GetProperty("faded").EnumerateArray())
        {
            var id = faded.GetProperty("screen").GetString()!;
            var only = faded.TryGetProperty("area", out var name) ? name.GetString() : null;
            foreach (var gamma in Gammas)
            {
                var frame = Image(id + ".jpg", gamma);
                var found = new List<string>();
                foreach (var area in Json($"ocr/screen/{id}.json").GetProperty("areas").EnumerateArray())
                {
                    if (only is not null && area.GetProperty("id").GetString() != only) continue;
                    var crop = RegionCropper.Crop(frame, Region(Values(area.GetProperty("region"))));
                    var lines = ReadingOf(area.GetProperty("lines")).Lines;
                    found.AddRange(FadedEdge.Lines(lines, (double)crop.Width / crop.Height, FadedEdge.Sampler(crop)).Order().Select(i => lines[i].Text));
                }
                Assert.True(Texts(faded.GetProperty("lines")).SequenceEqual(found),
                            FormattableString.Invariant($"{id} {only} gama {gamma}: {string.Join(" | ", found)}"));
            }
        }
    }

    private sealed class QueueReader : ITextReader
    {
        public Queue<Reading> Queue { get; } = new();
        public string Read(Frame image) => ReadLines(image, false).Text;
        public Reading ReadLines(Frame image, bool deep)
        {
            lock (Queue) return Queue.Count == 0 ? Reading.Empty : Queue.Dequeue();
        }
    }

    private sealed class CountingTranslator : ITextTranslator
    {
        public List<string> Requests { get; } = [];
        public Task<string> TranslateAsync(string text, CancellationToken cancellationToken = default)
        {
            lock (Requests)
            {
                Requests.Add(text);
                return Task.FromResult($"çeviri {Requests.Count}");
            }
        }
    }

    private sealed class Tv : IRegionSender
    {
        private readonly Dictionary<string, List<string>> shown = [];
        public void SendRegion(string id, string text, TextBox? box, double? lineHeight = null) => SendRegion(id, text, box, lineHeight, null, null);
        public void SendRegion(string id, string text, TextBox? box, double? lineHeight, IReadOnlyList<IconPlacement>? icons,
                               IReadOnlyList<ScreenTranslation.Item>? blocks)
        {
            lock (shown)
            {
                if (text.Length == 0) shown.Remove(id);
                else shown[id] = [.. (blocks ?? []).Select(item => item.Source)];
            }
        }
        public void ClearRegions() { lock (shown) shown.Clear(); }
        public List<string> Sources() { lock (shown) return [.. shown.Values.SelectMany(v => v).Order(StringComparer.Ordinal)]; }
    }

    private static List<string> Sorted(JsonElement texts) => [.. Texts(texts).Order(StringComparer.Ordinal)];

    /// <summary>Hazır alanlar sayfanın kenarını da okur; yalnız tuş çubuğu çizilir.</summary>
    [Fact]
    public async Task OnlyTheButtonsAreDrawnBesideThePage()
    {
        var passMs = Fixture.GetProperty("passMs").GetInt32();
        foreach (var buttons in Fixture.GetProperty("buttons").EnumerateArray())
        {
            var id = buttons.GetProperty("screen").GetString()!;
            var recorded = Json($"ocr/screen/{id}.json").GetProperty("presets").EnumerateArray().ToList();
            foreach (var gamma in Gammas)
            {
                var frame = Image(id + ".jpg", gamma);
                var detector = Detect(frame);
                var reader = new QueueReader();
                var tv = new Tv();
                long clock = 0;
                var watcher = new RegionWatcher(reader, new CountingTranslator(), tv, passMs, () => clock) { RereadsEveryPass = true, TranslatesUiCommands = true, OnPage = detector.OnPage };
                var presets = GameAreaPresets.Areas("GTA 6");
                Assert.Equal(recorded.Select(preset => preset.GetProperty("id").GetString()), presets.Select(preset => preset.Id));
                for (var pass = 0; pass < 4; pass++)
                {
                    reader.Queue.Clear();
                    foreach (var preset in recorded) reader.Queue.Enqueue(ReadingOf(preset.GetProperty("lines")));
                    await watcher.PassAsync(frame, presets);
                    clock += passMs;
                }
                Assert.Equal(Sorted(buttons.GetProperty("drawn")), tv.Sources());
            }
        }
    }

    /// <summary>Panel açık, kaydırılmış, yeniden başta: her paragraf kendi yerinde; dönülen paragraf motora gitmeden çizilir.</summary>
    [Fact]
    public async Task PanelParagraphsAreDrawnOnceAndRememberedWhenScrolled()
    {
        var passMs = Fixture.GetProperty("passMs").GetInt32();
        var reader = new QueueReader();
        var translator = new CountingTranslator();
        var tv = new Tv();
        long clock = 0;
        var watcher = new RegionWatcher(reader, translator, tv, passMs, () => clock) { RereadsEveryPass = true, TranslatesUiCommands = true };
        var index = 0;
        foreach (var step in Fixture.GetProperty("flow").EnumerateArray())
        {
            var id = step.GetProperty("screen").GetString()!;
            var screen = Json($"ocr/screen/{id}.json");
            var frame = Image(id + ".jpg");
            var drawn = Sorted(step.GetProperty("drawn"));
            var before = translator.Requests.Count;
            int? complete = null;
            for (var pass = 1; pass <= step.GetProperty("passes").GetInt32(); pass++)
            {
                var areas = new List<WatchedArea>();
                foreach (var area in screen.GetProperty("areas").EnumerateArray())
                {
                    areas.Add(new WatchedArea(area.GetProperty("id").GetString()!, "Screen text", Region(Values(area.GetProperty("region")))) { Auto = true });
                    reader.Queue.Enqueue(ReadingOf(area.GetProperty("lines")));
                }
                await watcher.PassAsync(frame, areas);
                Assert.Empty(reader.Queue);
                clock += passMs;
                if (tv.Sources().SequenceEqual(drawn)) complete ??= pass;
            }
            var name = $"{++index}. adım ({id})";
            Assert.True(drawn.SequenceEqual(tv.Sources()), $"{name}: {string.Join(" | ", tv.Sources())}");
            Assert.True(complete <= step.GetProperty("by").GetInt32(), $"{name}: {complete}. turda tamamlandı");
            Assert.True(step.GetProperty("requests").GetInt32() == translator.Requests.Count - before,
                        $"{name}: {string.Join(" | ", translator.Requests.Skip(before))}");
        }
    }

    [Fact]
    public void TextRules()
    {
        foreach (var item in Fixture.GetProperty("flat").EnumerateArray())
        {
            List<TextLine> lines = [.. item.GetProperty("boxes").EnumerateArray().Select(box => new TextLine("bir satır yazı", Box(Values(box))))];
            Assert.True(item.GetProperty("flat").GetBoolean() == RegionWatcher.IsFlat(lines, item.GetProperty("aspect").GetDouble()),
                        item.GetProperty("about").GetString());
        }
        foreach (var item in Fixture.GetProperty("article").EnumerateArray())
        {
            var text = item.GetProperty("text").GetString()!;
            List<TextWord> words = [.. text.Split(' ').Select(word => new TextWord(word, new TextBox(0, 0, 0.1, 0.1)))];
            Assert.True(item.GetProperty("expected").GetBoolean() == ButtonIcons.IsArticle(words), text);
        }
        foreach (var item in Fixture.GetProperty("garbled").EnumerateArray())
        {
            var text = item.GetProperty("text").GetString()!;
            Assert.True(item.GetProperty("expected").GetBoolean() == ScreenTextNoise.IsGarbled(text), text);
        }
        foreach (var item in Fixture.GetProperty("sameParagraph").EnumerateArray())
        {
            string a = item.GetProperty("a").GetString()!, b = item.GetProperty("b").GetString()!;
            Assert.True(item.GetProperty("same").GetBoolean() == TextMatch.IsSameParagraph(a, b), $"{a} / {b}");
        }
        foreach (var item in Fixture.GetProperty("scrolled").EnumerateArray())
        {
            static List<ScreenLock.Block> Blocks(JsonElement list) => [.. list.EnumerateArray().Select(block => new ScreenLock.Block(
                TextMatch.Normalize(block.GetProperty("text").GetString()!),
                new TextBox(0.02, block.GetProperty("top").GetDouble(), 0.25, block.GetProperty("bottom").GetDouble())))];
            Assert.True(item.GetProperty("scrolled").GetBoolean() == ScreenLock.Scrolled(Blocks(item.GetProperty("old")), Blocks(item.GetProperty("new"))),
                        item.GetProperty("about").GetString());
        }
    }
}
