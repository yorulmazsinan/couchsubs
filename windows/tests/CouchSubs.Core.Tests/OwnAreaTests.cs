// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Kendi ek alanın kenarını aşan yazı bütün olarak bir kez okunur (<see cref="OwnAreas"/>; CS-HHF85X, CS-226Y95). Ortak
/// deneme dosyası core/Tests/CouchSubsCoreTests/Fixtures/own-areas.json; gerçek kareler testdata/frames, okumaları
/// testdata/frames/ocr/screen. Mac/iPhone (OwnAreaTests.swift) ve Android (OwnAreaTest.kt) aynı dosyaları okur.
/// </summary>
public class OwnAreaTests
{
    private static JsonElement Fixture() => JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("own-areas.json"))).RootElement;

    private static string FramesDirectory([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "..", "testdata", "frames"));

    private static double[] Numbers(JsonElement element) => [.. element.EnumerateArray().Select(v => v.GetDouble())];
    private static string[] Strings(JsonElement element) => [.. element.EnumerateArray().Select(v => v.GetString()!)];
    private static TextBox Box(JsonElement element) => Numbers(element) is var b ? new TextBox(b[0], b[1], b[2], b[3]) : default;
    private static CropRegion Region(JsonElement element) => Numbers(element) is var r ? new CropRegion(r[1], r[3], r[0], r[2]) : new();
    private static TextBox[] Boxes(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var list) ? [.. list.EnumerateArray().Select(Box)] : [];

    [Fact]
    public void Split()
    {
        foreach (var item in Fixture().GetProperty("splits").EnumerateArray())
        {
            var (cut, inside) = OwnAreas.Split([.. item.GetProperty("lines").EnumerateArray().Select(line => line.GetArrayLength() == 0 ? (TextBox?)null : Box(line))],
                [.. item.GetProperty("owns").EnumerateArray().Select(Region)],
                item.TryGetProperty("clipped", out var clipped) ? [.. clipped.EnumerateArray().Select(v => v.GetInt32())] : new HashSet<int>(),
                item.TryGetProperty("held", out var held) && held.GetBoolean());
            var name = item.GetProperty("name").GetString();
            Assert.True(item.GetProperty("cut").EnumerateArray().Select(v => v.GetInt32()).SequenceEqual(cut), $"{name}: {string.Join(' ', cut)}");
            Assert.True(item.GetProperty("inside").EnumerateArray().Select(v => v.GetInt32()).SequenceEqual(inside), $"{name}: {string.Join(' ', inside)}");
        }
    }

    [Fact]
    public void Life()
    {
        foreach (var life in Fixture().GetProperty("lives").EnumerateArray())
        {
            var yields = new OwnAreaYield();
            foreach (var step in life.GetProperty("steps").EnumerateArray())
            {
                var at = step.GetProperty("at").GetInt64();
                if (!step.TryGetProperty("gone", out _))
                {
                    if (step.TryGetProperty("read", out _)) yields.Read("auto-1", Boxes(step, "read"), at);
                    if (step.TryGetProperty("reject", out _)) yields.Reject("auto-1", at);
                    yields.Offered("auto-1", Boxes(step, "rendered"), at);
                }
                yields.Expire(at);
                var taken = yields.In(Region(life.GetProperty("own")), at);
                var name = $"{life.GetProperty("name").GetString()} {at}";
                Assert.True(step.GetProperty("drawn").GetInt32() == taken.Drawn.Count, name);
                Assert.True(step.GetProperty("waiting").GetInt32() == taken.Waiting.Count, name);
            }
        }
    }

    [Fact]
    public void Summary()
    {
        foreach (var item in Fixture().GetProperty("summaries").EnumerateArray())
            Assert.Equal(item.GetProperty("line").GetString(), OwnAreas.Summary(item.GetProperty("areas").EnumerateArray().Select(area =>
                new WatchedArea(area.GetProperty("id").GetString()!, area.GetProperty("name").GetString()!, Region(area.GetProperty("region"))))));
    }

    // Gerçek kare: dedektör ve izleyici birlikte

    /// <summary>
    /// Karenin kayıtlı okuması; alanın kenarında kalan satır gerçek okumadaki gibi kesilir (yatayda sığan harfleri kalır,
    /// dikeyde yarısından azı görünen satır okunmaz). Okunan alan kırpılmış karenin boyundan tanınır.
    /// </summary>
    private sealed class Reader(string frame) : ITextReader
    {
        private readonly List<TextLine> lines = Load(frame);
        private readonly Dictionary<(int, int), CropRegion> regions = [];

        private static List<TextLine> Load(string frame)
        {
            using var recorded = JsonDocument.Parse(File.ReadAllText(Path.Combine(FramesDirectory(), "ocr", "screen", frame + ".json")));
            return [.. recorded.RootElement.GetProperty("lines").EnumerateArray().Where(line => line.TryGetProperty("box", out _)).Select(line =>
                new TextLine(line.GetProperty("text").GetString()!, Box(line.GetProperty("box")),
                             line.TryGetProperty("confidence", out var confidence) ? confidence.GetDouble() : null))];
        }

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
            foreach (var line in lines)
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
        public string? Fails { get; init; }

        public Task<string> TranslateAsync(string text, CancellationToken cancellationToken = default)
        {
            if (Fails is { } start && text.StartsWith(start, StringComparison.Ordinal)) throw new InvalidOperationException("çevrilemedi");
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
        /// <summary>Alanların ekrandaki kutuları.</summary>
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

    private sealed record Outcome(Dictionary<string, List<string>> Texts, bool Overlaps, List<string> Log)
    {
        public override string ToString() => string.Join("; ", Texts.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}: {string.Join(" | ", pair.Value)}"));
    }

    /// <summary>
    /// Kare 60 kez (100 ms arayla) gelir; izleyici her 500 ms'de bir tur atar. <paramref name="wired"/> false: eski
    /// davranış; kendi alan dedektörde yalnız dışlanır ve otomatik alanlarla birbirinden habersiz okunur (iki ayrı izleyici).
    /// </summary>
    private static async Task<Outcome> RunAsync(string name, CropRegion own, bool wired = true, Func<ScreenTextKind, bool>? allows = null)
    {
        var image = Jpeg.Load(Path.Combine(FramesDirectory(), name + ".jpg"));
        var reader = new Reader(name);
        var detector = new ScreenTextDetector();
        var server = new Server();
        var translator = new Translator();
        long time = 0;
        var log = new List<string>();
        RegionWatcher Watcher()
        {
            var watcher = new RegionWatcher(reader, translator, server, clock: () => time) { TranslatesUiCommands = true };
            if (allows is not null) watcher.Allows = allows;
            watcher.Rejected += detector.Reject;
            watcher.Log += log.Add;
            return watcher;
        }
        RegionWatcher first = Watcher(), second = Watcher();
        var subtitle = new CropRegion(0.72, 0.97, 0.14, 0.86);
        var mine = new WatchedArea("own", "Bildirim", own);
        for (var step = 0; step < 60; step++)
        {
            time = step * ScreenTextDetector.SampleIntervalMs;
            detector.Sample(image, time, wired ? [] : [own], subtitle, wired ? [own] : null);
            if (step % 5 != 0) continue;
            IReadOnlyList<WatchedArea> areas = [mine, .. detector.Areas];
            reader.Expect(image, areas);
            if (wired) await first.PassAsync(image, areas);
            else
            {
                await first.PassAsync(image, [mine]);
                await second.PassAsync(image, detector.Areas);
            }
        }
        var others = server.Shown.Where(pair => pair.Key != "own").SelectMany(pair => pair.Value.Select(item => item.Box)).ToList();
        var overlaps = server.Shown.TryGetValue("own", out var boxes) && boxes.Any(item => OwnAreas.Covers(others, item.Box));
        return new Outcome(server.Shown.ToDictionary(pair => pair.Key, pair => pair.Value.Select(translator.Source).ToList()), overlaps, log);
    }

    /// <summary>
    /// Kartı kesen kendi alanla yazı bütün ve bir kez çizilir; yazı alanın tamamen içindeyse yalnız kendi alan okur. Eski
    /// davranışla (<c>wired: false</c>) aynı karelerde yazı kesiliyor ya da iki kutu üst üste çiziliyordu.
    /// </summary>
    [Fact]
    public async Task RealFrames()
    {
        foreach (var item in Fixture().GetProperty("frames").EnumerateArray())
        {
            var frame = item.GetProperty("frame").GetString()!;
            var name = $"{frame}: {item.GetProperty("name").GetString()}";
            var own = Region(item.GetProperty("own"));
            var whole = Strings(item.GetProperty("whole"));
            var now = await RunAsync(frame, own);
            Assert.False(now.Overlaps, $"{name} {now}");
            var others = now.Texts.Where(pair => pair.Key != "own").SelectMany(pair => pair.Value).ToList();
            foreach (var text in whole) Assert.True(others.Count(other => other == text) == 1, $"{name} {now}");
            foreach (var text in Strings(item.GetProperty("ownKeeps")))
            {
                Assert.True(now.Texts.GetValueOrDefault("own")?.Count(line => line == text) == 1, $"{name} {now}");
                Assert.DoesNotContain(text, others);
            }
            if (item.TryGetProperty("others", out var stays)) foreach (var text in Strings(stays)) Assert.True(others.Contains(text), $"{name} {now}");
            Assert.True(now.Log.Count(line => line == OwnAreas.YieldLine("Bildirim")) == (whole.Length == 0 ? 0 : 1), name);
            Assert.DoesNotContain(OwnAreas.BackLine("Bildirim"), now.Log);
            if (whole.Length == 0) continue;
            var before = await RunAsync(frame, own, wired: false);
            var cut = whole.Any(text => !before.Texts.Any(pair => pair.Key != "own" && pair.Value.Contains(text)));
            Assert.True(cut || before.Overlaps, $"eski davranış: yazı kesik ya da iki kutu {name} {before}");
        }
    }

    /// <summary>Ayarlar'da kapalı tür: otomatik alan yazıyı çizmez, kendi alan eskisi gibi okur.</summary>
    [Fact]
    public async Task ClosedKindsLeaveTheOwnAreaAlone()
    {
        var own = new CropRegion(0.44, 0.70, 0.65, 0.90);
        var closed = await RunAsync("gta6-1717-kart-casa", own, allows: kind => kind == ScreenTextKind.Phone);
        var before = await RunAsync("gta6-1717-kart-casa", own, wired: false, allows: kind => kind == ScreenTextKind.Phone);
        Assert.Equal(before.ToString(), closed.ToString());
        Assert.Equal(2, closed.Texts["own"].Count);
        Assert.DoesNotContain(OwnAreas.YieldLine("Bildirim"), closed.Log);
    }

    // İzleyici tek başına

    /// <summary>Bir kare, kendi alan ve yazıyı bütün okuyan otomatik alan.</summary>
    private sealed record Scene(string Frame, CropRegion Own, CropRegion Auto, bool Menu = false, Func<ScreenTextKind, bool>? Allows = null);

    private static readonly Scene Casa = new("gta6-1717-kart-casa", new CropRegion(0.44, 0.70, 0.65, 0.90), new CropRegion(0.306, 0.639, 0.5, 0.8125));

    /// <summary>
    /// Casa kartı (<paramref name="scene"/> verilmezse), kartın sağ yarısında kendi alan; <paramref name="offered"/>: otomatik
    /// alan bu turda önerildi mi (500 ms'de bir tur). Her turun sonunda kendi alanın çizili yazıları döner.
    /// </summary>
    private static async Task<(Server Server, List<string> Log, List<List<string>> Own)> PassesAsync(int count, Func<int, bool> offered, string? fails = null,
        string whole = "auto-1", Scene? scene = null)
    {
        scene ??= Casa;
        var image = Jpeg.Load(Path.Combine(FramesDirectory(), scene.Frame + ".jpg"));
        var reader = new Reader(scene.Frame);
        var translator = new Translator { Fails = fails };
        var server = new Server();
        var own = new WatchedArea("own", "Bildirim", scene.Own);
        var auto = new WatchedArea(whole, ScreenTextDetector.AreaName, scene.Auto) { Auto = true, Menu = scene.Menu };
        reader.Expect(image, [own, auto]);
        long time = 0;
        var log = new List<string>();
        var shown = new List<List<string>>();
        var watcher = new RegionWatcher(reader, translator, server, clock: () => time) { TranslatesUiCommands = scene.Menu, Allows = scene.Allows };
        watcher.Log += log.Add;
        for (var turn = 0; turn < count; turn++)
        {
            time = turn * 500;
            await watcher.PassAsync(image, offered(turn) ? [own, auto] : [own]);
            shown.Add(server.Shown.TryGetValue("own", out var items) ? [.. items.Select(translator.Source)] : []);
        }
        return (server, log, shown);
    }

    /// <summary>Bütün yazıyı okuyan alan kalkınca kendi alan 1 sn sonra yeniden okur; arada gidip gelmez.</summary>
    [Fact]
    public async Task OwnAreaReadsAgainOnceTheWholeTextIsGone()
    {
        var (server, log, own) = await PassesAsync(12, turn => turn < 5);
        Assert.All(own.Take(7), Assert.Empty);
        Assert.Contains("a buffalo skull chain a safe here.", own[11]);
        Assert.DoesNotContain("auto-1", server.Shown.Keys);
        Assert.Single(log, OwnAreas.YieldLine("Bildirim"));
        Assert.Single(log, OwnAreas.BackLine("Bildirim"));
    }

    /// <summary>Görev satırının alanı (<see cref="MissionLine.AreaId"/>, #1978) kendi alanın kenarını aşsa da kendi alan yol vermez, okumayı sürdürür.</summary>
    [Fact]
    public async Task OwnAreaDoesNotYieldToTheMissionLine()
    {
        var (_, log, own) = await PassesAsync(8, _ => true, whole: MissionLine.AreaId);
        var (_, _, alone) = await PassesAsync(8, _ => false);
        Assert.NotEmpty(alone[7]);
        Assert.Equal(alone.Select(texts => string.Join(" | ", texts)), own.Select(texts => string.Join(" | ", texts)));
        Assert.DoesNotContain(OwnAreas.YieldLine("Bildirim"), log);
    }

    /// <summary>
    /// Haritanın tuş çubuğunu ortadan kesen kendi alan, dedektör menü durumunda (CS-M56QGJ): otomatik alan çubuğu bütün çizdiği
    /// sürece kendi alan yol verir. Türü seçen ayar iki yolda aynı olmalı: menüler kapalıyken çubuk yardım, açıkken menüdür.
    /// İkisi de kapalıysa otomatik alan çizmez, kendi alan okumayı sürdürür.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task OwnAreaYieldsToTheMapButtonBarInMenuState(bool menus, bool help)
    {
        var scene = new Scene("gta6-harita-kart", new CropRegion(0.70, 0.97, 0.80, 0.90), new CropRegion(0.68, 0.98, 0.82, 0.99), Menu: true,
            Allows: kind => kind switch { ScreenTextKind.Menu => menus, ScreenTextKind.Help => help, _ => kind != ScreenTextKind.Other });
        var (server, log, own) = await PassesAsync(8, _ => true, scene: scene);
        if (menus || help)
        {
            Assert.Contains("auto-1", server.Shown.Keys);
            Assert.Empty(own[7]);
            Assert.Single(log, OwnAreas.YieldLine("Bildirim"));
        }
        else
        {
            Assert.DoesNotContain("auto-1", server.Shown.Keys);
            Assert.NotEmpty(own[7]);
            Assert.DoesNotContain(OwnAreas.YieldLine("Bildirim"), log);
        }
    }

    /// <summary>Bütün yazı sonradan bulunuyor: kesik kutu bütün yazı çizilene dek yerinde kalır, çizilince aynı turda kalkar.</summary>
    [Fact]
    public async Task TheCutBoxGivesWayWhenTheWholeTextIsDrawn()
    {
        var (server, _, own) = await PassesAsync(8, turn => turn >= 3);
        Assert.NotEmpty(own[3]);
        Assert.Empty(own[4]);
        Assert.Empty(own[7]);
        Assert.Contains("auto-1", server.Shown.Keys);
    }

    /// <summary>Bütün yazı okundu ama çevrilemedi: kendi alan 2 sn'den çok beklemez (yazıyı kimsenin okumadığı durum olmaz).</summary>
    [Fact]
    public async Task OwnAreaDoesNotWaitForATextThatIsNeverDrawn()
    {
        var (_, _, own) = await PassesAsync(12, _ => true, fails: "Yasmani");
        Assert.Empty(own[1]);
        Assert.Contains("a buffalo skull chain a safe here.", own[11]);
    }
}
