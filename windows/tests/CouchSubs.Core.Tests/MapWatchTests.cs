// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Harita ekranda durdukça açık sayılır, sonradan açılan görev kartı bütün çevrilir; harita kapanınca altyazı hemen döner
/// (<see cref="MapWatch"/>, <see cref="ScreenTextDetector.NoteMap"/>, <see cref="ScreenLock.Appeared"/>; CS-37EEVX, CS-M56QGJ).
/// Ortak deneme dosyası core/Tests/CouchSubsCoreTests/Fixtures/map-watch.json; gerçek kareler testdata/frames, okumaları
/// testdata/frames/ocr/screen. Mac/iPhone (MapWatchTests.swift) ve Android (MapWatchTest.kt) aynı dosyaları okur.
/// </summary>
public class MapWatchTests
{
    private static JsonElement Fixture() => JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("map-watch.json"))).RootElement;

    private static string FramesDirectory([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "..", "testdata", "frames"));

    private static double[] Numbers(JsonElement element) => [.. element.EnumerateArray().Select(v => v.GetDouble())];
    private static TextBox Box(JsonElement element) => Numbers(element) is var b ? new TextBox(b[0], b[1], b[2], b[3]) : default;
    private static HashSet<string> Names(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var list) ? [.. list.EnumerateArray().Select(v => v.GetString()!)] : [];

    [Fact]
    public void Lives()
    {
        foreach (var life in Fixture().GetProperty("lives").EnumerateArray())
        {
            var watch = new MapWatch();
            foreach (var step in life.GetProperty("steps").EnumerateArray())
            {
                var at = step.GetProperty("at").GetInt64();
                var name = $"{life.GetProperty("name").GetString()} {at}";
                watch.Keep(Names(step, "ids"), Names(step, "offered"));
                foreach (var id in Names(step, "read")) watch.Read(id, at);
                foreach (var id in Names(step, "lose")) watch.Lose(id);
                foreach (var id in Names(step, "release")) watch.Release(id);
                var settle = step.GetProperty("settle");
                bool? expected = settle.ValueKind == JsonValueKind.Null ? null : settle.GetBoolean();
                Assert.True(expected == watch.Settle(at), name);
                Assert.True(step.GetProperty("shown").GetBoolean() == watch.Shown(at), name);
            }
        }
    }

    /// <summary>Kilitli düzende boş yerde beliren uzun paragraf ekranı değiştirir (<see cref="ScreenLock.Appeared"/>).</summary>
    [Fact]
    public void AppearedParagraph()
    {
        static List<ScreenLock.Block> Blocks(JsonElement list) =>
            [.. list.EnumerateArray().Select(block => new ScreenLock.Block(block.GetProperty("key").GetString()!, Box(block.GetProperty("box"))))];
        foreach (var item in Fixture().GetProperty("appeared").EnumerateArray())
            Assert.True(item.GetProperty("expected").GetBoolean() == ScreenLock.Appeared(Blocks(item.GetProperty("old")), Blocks(item.GetProperty("new"))),
                        item.GetProperty("name").GetString());
    }

    /// <summary>
    /// Panelin kenarını aşan yazının alanı kenarda kesilmez (<see cref="ScreenTextDetector.Clipped"/>, CS-4RTRJH); listenin
    /// alanı kesilir.
    /// </summary>
    [Fact]
    public void PanelEdge()
    {
        foreach (var item in Fixture().GetProperty("edges").EnumerateArray())
        {
            static List<int> Tiles(JsonElement runs) => [.. runs.EnumerateArray().SelectMany(run =>
                Enumerable.Range(run[1].GetInt32(), run[2].GetInt32() - run[1].GetInt32() + 1).Select(column => run[0].GetInt32() * ScreenTextDetector.Columns + column))];
            var bright = Tiles(item.GetProperty("bright")).ToHashSet();
            var region = new CropRegion(0.2, 0.8, 0.1, 0.9);
            var clipped = ScreenTextDetector.Clipped(region, Tiles(item.GetProperty("tiles")), (item.GetProperty("left").GetBoolean(), item.GetProperty("width").GetInt32()),
                                                     tile => !bright.Contains(tile));
            var sides = Numbers(item.GetProperty("expected"));
            Assert.True(clipped == region with { Left = sides[0], Right = sides[1] }, $"{item.GetProperty("name").GetString()}: {clipped}");
        }
    }

    // Gerçek kare: dedektör ve izleyici birlikte

    /// <summary>
    /// Karenin kayıtlı okuması; alanın kenarında kalan satır gerçek okumadaki gibi kesilir. Okunan alan kırpılmış karenin
    /// boyundan tanınır.
    /// </summary>
    private sealed class Reader : ITextReader
    {
        public List<TextLine> Lines { get; set; } = [];
        private readonly Dictionary<(int, int), CropRegion> regions = [];

        public void Expect(Frame image, IEnumerable<WatchedArea> areas)
        {
            foreach (var area in areas)
            {
                var crop = RegionCropper.Crop(image, area.Region);
                regions[(crop.Width, crop.Height)] = area.Region;
                regions[(crop.Width * 2, crop.Height * 2)] = area.Region;
            }
        }

        public string Read(Frame image) => "";

        public Reading ReadLines(Frame image, bool deep)
        {
            if (!regions.TryGetValue((image.Width, image.Height), out var r)) return Reading.Empty;
            double width = r.Right - r.Left, height = r.Bottom - r.Top;
            var result = new List<TextLine>();
            foreach (var line in Lines)
            {
                var b = line.Box!.Value;
                double left = Math.Max(b.Left, r.Left), right = Math.Min(b.Right, r.Right), top = Math.Max(b.Top, r.Top), bottom = Math.Min(b.Bottom, r.Bottom);
                if (right <= left || bottom - top < 0.5 * (b.Bottom - b.Top)) continue;
                var from = (int)Math.Round(line.Text.Length * (left - b.Left) / (b.Right - b.Left), MidpointRounding.AwayFromZero);
                var to = (int)Math.Round(line.Text.Length * (right - b.Left) / (b.Right - b.Left), MidpointRounding.AwayFromZero);
                var text = line.Text[from..to].Trim();
                if (text.Length == 0) continue;
                result.Add(new TextLine(text, new TextBox((left - r.Left) / width, (top - r.Top) / height, (right - r.Left) / width, (bottom - r.Top) / height),
                                        line.Confidence));
            }
            return new Reading(result);
        }
    }

    /// <summary>Çeviri yerine sıra numarası döner ("satır 3"); kutunun kaynağı <see cref="Source"/>'tan okunur.</summary>
    private sealed class Translator : ITextTranslator
    {
        private readonly List<string> sources = [];

        public Task<string> TranslateAsync(string text, CancellationToken cancellationToken = default)
        {
            lock (sources)
            {
                sources.Add(text);
                return Task.FromResult($"satır {sources.Count - 1}");
            }
        }

        public string Source(ScreenTranslation.Item item)
        {
            var words = item.Translation.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var found = words.Select((word, i) => word is "satır" or "SATIR" ? sources[int.Parse(words[i + 1])] : null).OfType<string>().ToList();
            return found.Count == 0 ? item.Translation : string.Join(' ', found);
        }
    }

    private sealed class Server : IRegionSender
    {
        public Dictionary<string, IReadOnlyList<ScreenTranslation.Item>> Shown { get; } = [];
        public void SendRegion(string id, string text, TextBox? box, double? lineHeight = null) => SendRegion(id, text, box, lineHeight, null, null);
        public void SendRegion(string id, string text, TextBox? box, double? lineHeight, IReadOnlyList<IconPlacement>? icons,
                               IReadOnlyList<ScreenTranslation.Item>? blocks)
        {
            if (text.Length == 0 || blocks is null) Shown.Remove(id);
            else Shown[id] = blocks;
        }
        public void ClearRegions() => Shown.Clear();
    }

    /// <summary>
    /// Kare: siyahı <paramref name="black"/> kadar yükseltilmiş (yakalama programı) ve <paramref name="patch"/> verilirse kartın
    /// yerine haritanın başka karoları. <paramref name="sea"/>: sağdaki koyu deniz (<see cref="Sea"/>).
    /// </summary>
    private static Frame Picture(Frame image, int black, JsonElement? patch = null, JsonElement? sea = null)
    {
        var pixels = (byte[])image.Pixels.Clone();
        if (patch is { } part)
        {
            double[] to = Numbers(part.GetProperty("to")), from = Numbers(part.GetProperty("from"));
            double w = (double)image.Width / ScreenTextDetector.Columns, h = (double)image.Height / ScreenTextDetector.Rows;
            int left = (int)(to[0] * w), top = (int)(to[1] * h), width = (int)((to[2] - to[0]) * w), height = (int)((to[3] - to[1]) * h);
            for (var y = 0; y < height; y++)
                Array.Copy(image.Pixels, ((int)(from[1] * h) + y) * image.Stride + (int)(from[0] * w) * 4, pixels, (top + y) * image.Stride + left * 4, width * 4);
        }
        if (sea is { } dark) Sea(pixels, image, dark, patch is null);
        if (black > 0)
            for (var i = 0; i < pixels.Length; i++)
                if (i % 4 != 3) pixels[i] = (byte)(black + pixels[i] * (255 - black) / 255);
        return new Frame(pixels, image.Width, image.Height, image.Stride);
    }

    /// <summary>
    /// column karosundan sağı GTA 6 haritasının koyu denizi olur (CS-4RTRJH): keep dikdörtgenlerinin (ilki görev kartı) açık
    /// yazısı kalır, kartın zemini biraz daha açıktır; kart yokken (<paramref name="card"/> false) yeri de denizdir.
    /// </summary>
    private static void Sea(byte[] pixels, Frame image, JsonElement sea, bool card)
    {
        List<double[]> keep = [.. sea.GetProperty("keep").EnumerateArray().Select(Numbers)];
        for (var y = image.Height * 88 / 1000; y < image.Height; y++)
            for (var x = sea.GetProperty("column").GetInt32() * image.Width / ScreenTextDetector.Columns; x < image.Width; x++)
            {
                double fx = (x + 0.5) / image.Width, fy = (y + 0.5) / image.Height;
                var inside = keep.FindIndex(k => fx > k[0] && fx < k[2] && fy > k[1] && fy < k[3]);
                var at = y * image.Stride + x * 4;
                var luma = (299 * pixels[at + 2] + 587 * pixels[at + 1] + 114 * pixels[at]) / 1000;
                if (inside == 0 ? card && luma >= 120 : inside > 0 && luma >= 150) continue;
                (pixels[at + 2], pixels[at + 1], pixels[at]) = inside == 0 && card ? ((byte)30, (byte)32, (byte)42) : ((byte)22, (byte)26, (byte)56);
            }
    }

    /// <summary>Kartsız (<paramref name="from"/>) ile kartlı kare arası: kart belirirken, yüzde <paramref name="share"/>.</summary>
    private static Frame Blend(Frame from, Frame to, int share)
    {
        var pixels = new byte[from.Pixels.Length];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)((from.Pixels[i] * (100 - share) + to.Pixels[i] * share) / 100);
        return new Frame(pixels, from.Width, from.Height, from.Stride);
    }

    /// <summary>Kartın belirme adımları (fade: yüzde; her biri fadeMs).</summary>
    private static (int[] Shares, int Ms) Fade(JsonElement scene) =>
        scene.TryGetProperty("fade", out var fade) ? ([.. fade.EnumerateArray().Select(v => v.GetInt32())], scene.GetProperty("fadeMs").GetInt32()) : ([], 0);

    /// <summary>Aynı boyda karanlık, düz kare (harita kapandı, oyun sürüyor).</summary>
    private static Frame Dark(Frame image)
    {
        var pixels = new byte[image.Pixels.Length];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = i % 4 == 3 ? (byte)255 : (byte)12;
        return new Frame(pixels, image.Width, image.Height, image.Stride);
    }

    /// <summary>
    /// Haritanın açılışından sonra (ms) menü durumunun (Menu) ve altyazı bekletmesinin (Held) değiştiği anlar, kart açıkken
    /// (Texts) ve harita kapandıktan sonra (Left) çizili yazılar, "harita kapandı" satırları (Closed).
    /// </summary>
    private sealed record Outcome(List<(long At, bool On)> Menu, List<(long At, bool On)> Held, List<string> Texts, List<string> Left, int Closed);

    /// <summary>
    /// Karanlık oyun (1 sn), kartsız harita, (varsa) kartın belirişi, kartlı harita, yeniden oyun (3 sn). Örnek 100 ms'de bir,
    /// tur 500 ms'de (passMs) bir.
    /// <paramref name="menus"/> false: Ayarlar'da "Görev ve İpuçları" seçili.
    /// </summary>
    private static async Task<Outcome> RunAsync(JsonElement scene, bool menus)
    {
        var frame = scene.GetProperty("frame").GetString()!;
        var image = Jpeg.Load(Path.Combine(FramesDirectory(), frame + ".jpg"));
        using var recorded = JsonDocument.Parse(File.ReadAllText(Path.Combine(FramesDirectory(), "ocr", "screen", frame + ".json")));
        List<TextLine> lines = [.. recorded.RootElement.GetProperty("lines").EnumerateArray().Where(line => line.TryGetProperty("box", out _)).Select(line =>
            new TextLine(line.GetProperty("text").GetString()!, Box(line.GetProperty("box")),
                         line.TryGetProperty("confidence", out var confidence) ? confidence.GetDouble() : null))];
        var patch = scene.GetProperty("patch");
        var to = Numbers(patch.GetProperty("to"));
        List<TextLine> bare = [.. lines.Where(line =>
        {
            var box = line.Box!.Value;
            double x = (box.Left + box.Right) / 2 * ScreenTextDetector.Columns, y = (box.Top + box.Bottom) / 2 * ScreenTextDetector.Rows;
            return !(x > to[0] && x < to[2] && y > to[1] && y < to[3]);
        })];
        var black = scene.GetProperty("black").GetInt32();
        int mapMs = scene.GetProperty("mapMs").GetInt32(), cardMs = scene.GetProperty("cardMs").GetInt32();
        JsonElement? sea = scene.TryGetProperty("sea", out var dark) ? dark : null;
        var passMs = scene.TryGetProperty("passMs", out var turn) ? turn.GetInt32() : 500;
        Frame game = Dark(image), map = Picture(image, black, patch, sea), card = Picture(image, black, null, sea);
        var fade = Fade(scene);
        (Frame Image, List<TextLine> Lines, int Ms)[] stages =
            [(game, [], 1000), (map, bare, mapMs), .. fade.Shares.Select(share => (Blend(map, card, share), share > 50 ? lines : bare, fade.Ms)),
             (card, lines, cardMs), (game, [], 3000)];
        var reader = new Reader();
        var detector = new ScreenTextDetector();
        var server = new Server();
        var translator = new Translator();
        long time = 0;
        var closed = 0;
        var watcher = new RegionWatcher(reader, translator, server, clock: () => time)
        {
            TranslatesUiCommands = true,
            Allows = kind => menus || kind is not (ScreenTextKind.Menu or ScreenTextKind.Other),
            Rejected = detector.Reject,
            OnMap = shown => detector.NoteMap(shown, time),
            Log = line => { if (line == MapWatch.ClosedLine) closed++; },
        };
        var subtitle = new CropRegion(0.72, 0.97, 0.14, 0.70);
        CropRegion? own = scene.GetProperty("own") is { ValueKind: JsonValueKind.Array } place && Numbers(place) is var o
            ? new CropRegion(o[1], o[3], o[0], o[2]) : null;
        IReadOnlyList<WatchedArea> set = own is { } region ? [new WatchedArea("own", "Telefon", region)] : GameAreaPresets.Areas("Grand Theft Auto VI");
        List<(long At, bool On)> menu = [], held = [];
        List<string> texts = [];
        List<string> Drawn() => [.. server.Shown.Values.SelectMany(items => items.Select(translator.Source))];
        for (var stage = 0; stage < stages.Length; stage++)
        {
            var (shown, read, ms) = stages[stage];
            reader.Lines = read;
            for (var step = 0; step < ms / ScreenTextDetector.SampleIntervalMs; step++)
            {
                detector.Sample(shown, time, [], subtitle, own is { } mine ? [mine] : null);
                if (time % passMs == 0)
                {
                    IReadOnlyList<WatchedArea> areas = [.. set, .. detector.Areas];
                    reader.Expect(shown, areas);
                    await watcher.PassAsync(shown, areas, time);
                }
                bool inMenu = detector.InMenu, holds = inMenu || watcher.MapRecentlyRead;
                if (inMenu != (menu.Count > 0 && menu[^1].On)) menu.Add((time - 1000, inMenu));
                if (holds != (held.Count > 0 && held[^1].On)) held.Add((time - 1000, holds));
                time += ScreenTextDetector.SampleIntervalMs;
            }
            if (stage == stages.Length - 2) texts = Drawn();
        }
        return new Outcome(menu, held, texts, Drawn(), closed);
    }

    /// <summary>
    /// Harita açık menüyü sürdürürken okunan konuşma satırı önceliklidir: menü hemen biter (#1240). İzleyici artık bildirmiyorsa
    /// (tur dönmüyor) harita <see cref="ScreenTextDetector.MapNoteMs"/> sonra sayılmaz, menü takılı kalmaz.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DialogueAndSilenceEndTheMap(bool speaks)
    {
        var image = Jpeg.Load(Path.Combine(FramesDirectory(), "gta6-harita-kart.jpg"));
        var detector = new ScreenTextDetector();
        long time = 0;
        void Play(int ms, bool noted)
        {
            for (var step = 0; step < ms / 100; step++)
            {
                detector.Sample(image, time, []);
                if (noted) detector.NoteMap(true, time);
                time += 100;
            }
        }
        Play(8000, noted: true);
        Assert.True(detector.InMenu);
        if (speaks)
        {
            detector.NoteDialogue(time);
            Assert.False(detector.InMenu);
            Play(1000, noted: true);
            Assert.False(detector.InMenu);
            return;
        }
        Play(ScreenTextDetector.MapNoteMs - 500, noted: false);
        Assert.True(detector.InMenu);
        Play(1000, noted: false);
        Assert.False(detector.InMenu);
    }

    /// <summary>
    /// Yavaş okuma sürerken kart açıldı, sonra eski yazının reddi geldi: alan yine kalkar ama okunan kareden sonra değişen
    /// karolar reddedilmez, kart bütün önerilir. Okunan kare kartlıysa (ya da zamanı bilinmiyorsa) ret eskisi gibidir.
    /// </summary>
    [Fact]
    public void LateReject()
    {
        foreach (var scene in Fixture().GetProperty("lateRejects").EnumerateArray())
        {
            var name = scene.GetProperty("name").GetString()!;
            var image = Jpeg.Load(Path.Combine(FramesDirectory(), scene.GetProperty("frame").GetString() + ".jpg"));
            var black = scene.GetProperty("black").GetInt32();
            Frame map = Picture(image, black, scene.GetProperty("patch")), card = Picture(image, black);
            var noted = scene.GetProperty("noted").GetBoolean();
            List<double[]> lines = [.. scene.GetProperty("card").EnumerateArray().Select(Numbers)];
            // Alan kartın satırlarının ne kadarını kaplıyor (0-1).
            double Share(CropRegion r) => lines.Average(b => Math.Max(0, Math.Min(b[2], r.Right) - Math.Max(b[0], r.Left))
                * Math.Max(0, Math.Min(b[3], r.Bottom) - Math.Max(b[1], r.Top)) / ((b[2] - b[0]) * (b[3] - b[1])));
            bool Covered(Func<long, long?> readAt)
            {
                var detector = new ScreenTextDetector();
                long time = 0;
                void Play(Frame frame, int ms)
                {
                    for (var step = 0; step < ms / 100; step++, time += 100)
                    {
                        if (noted && time % 500 == 0) detector.NoteMap(true, time);
                        detector.Sample(frame, time, [], new CropRegion(0.72, 0.97, 0.14, 0.70));
                    }
                }
                Play(map, scene.GetProperty("mapMs").GetInt32());
                var read = time - 100;
                var ids = detector.Areas.Select(area => area.Id).ToHashSet();
                Play(card, scene.GetProperty("rejectMs").GetInt32());
                // Harita okunurken önerilmişti, okuma sürerken kart onun yerinde açıldı.
                var old = detector.Areas.Where(area => ids.Contains(area.Id)).MaxBy(area => Share(area.Region))!;
                Assert.True(Share(old.Region) > 0.5, name);
                detector.Reject(old.Id, readAt(read));
                Assert.DoesNotContain(detector.Areas, area => area.Id == old.Id);
                Play(card, 3000);
                return detector.Areas.Any(area => Share(area.Region) > 0.95);
            }
            Assert.True(Covered(read => read), name);
            Assert.False(Covered(read => read + 100), name);
            Assert.False(Covered(_ => null), name);
        }
    }

    /// <summary>
    /// Harita 8 sn hareketsiz durduktan sonra açılan kart bütün ve bir kez çevrilir (menüler kapalıyken de). Altyazı bekletmesi
    /// arada gidip gelmez, harita kapanınca en geç bir tur sonra biter; menü durumu açıldıysa harita kapanana dek sürer.
    /// </summary>
    [Fact]
    public async Task RealFrames()
    {
        foreach (var scene in Fixture().GetProperty("scenes").EnumerateArray())
            foreach (var menus in new[] { true, false })
            {
                var fade = Fade(scene);
                var closes = scene.GetProperty("mapMs").GetInt32() + fade.Shares.Length * fade.Ms + scene.GetProperty("cardMs").GetInt32();
                var result = await RunAsync(scene, menus);
                var name = $"{scene.GetProperty("frame").GetString()} +{scene.GetProperty("black").GetInt32()} {scene.GetProperty("name").GetString()}, "
                    + $"menüler {menus}: menü {string.Join(' ', result.Menu)}, bekletme {string.Join(' ', result.Held)}, {string.Join(" | ", result.Texts)}";
                Assert.True(result.Held is [{ On: true, At: <= 1000 }, { On: false } end] && end.At >= closes && end.At <= closes + 500, name);
                Assert.True(result.Menu is [] || (result.Menu is [{ On: true }, { On: false } last] && last.At >= closes), name);
                foreach (var text in scene.GetProperty("card").EnumerateArray())
                    Assert.True(result.Texts.Count(line => line == text.GetString()) == 1, name);
                Assert.True(result.Left.Count == 0, $"{name}; kalan {string.Join(" | ", result.Left)}");
                Assert.True(result.Closed == 1, name);
            }
    }
}
