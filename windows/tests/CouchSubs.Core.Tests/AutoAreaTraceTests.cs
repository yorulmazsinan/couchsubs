// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Otomatik ekran yazısı alanlarının yeri günlükte (<see cref="AutoAreaTrace"/>; CS-HHF85X). Ortak deneme dosyası
/// core/Tests/CouchSubsCoreTests/Fixtures/auto-area-trace.json; Mac/iPhone (AutoAreaTraceTests.swift) ve Android
/// (AutoAreaTraceTest.kt) aynı dosyayı okur.
/// </summary>
public class AutoAreaTraceTests
{
    private static CropRegion Region(JsonElement element)
    {
        double[] r = [.. element.EnumerateArray().Select(v => v.GetDouble())];
        return new CropRegion(r[1], r[3], r[0], r[2]);
    }

    private static TextBox Box(JsonElement element)
    {
        double[] b = [.. element.EnumerateArray().Select(v => v.GetDouble())];
        return new TextBox(b[0], b[1], b[2], b[3]);
    }

    [Fact]
    public void Fixture()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("auto-area-trace.json")));
        var root = fixture.RootElement;
        foreach (var item in root.GetProperty("places").EnumerateArray())
            Assert.Equal(item.GetProperty("text").GetString(), AutoAreaTrace.Places(
                [.. item.GetProperty("areas").EnumerateArray().Select(area => new AutoAreaTrace.Place(Region(area.GetProperty("region")), area.GetProperty("left").GetInt32()))],
                item.GetProperty("rejected").GetInt32()));
        foreach (var item in root.GetProperty("cuts").EnumerateArray())
            Assert.Equal(item.GetProperty("line").GetString(), AutoAreaTrace.CutLine(Region(item.GetProperty("region")),
                [.. item.GetProperty("lines").EnumerateArray().Select(line => new TextLine(line.GetProperty("text").GetString()!, Box(line.GetProperty("box"))))]));
        foreach (var item in root.GetProperty("rejects").EnumerateArray())
            Assert.Equal(item.GetProperty("line").GetString(), AutoAreaTrace.RejectLine(Region(item.GetProperty("region")),
                [.. item.GetProperty("ages").EnumerateArray().Select(v => v.GetInt64())]));
        foreach (var item in root.GetProperty("left").EnumerateArray())
        {
            var rejected = item.GetProperty("rejected").EnumerateArray().Select(v => (v[0].GetInt32(), v[1].GetInt32())).ToHashSet();
            Assert.Equal(item.GetProperty("count").GetInt32(),
                AutoAreaTrace.LeftRejected(Region(item.GetProperty("region")), (column, row) => rejected.Contains((column, row))));
        }
    }

    [Fact]
    public void AreaLineIsWrittenAgainOnlyWhenRejectedTilesAppearOnTheLeft()
    {
        var log = new AutoAreaLog();
        CropRegion card = new(0.36, 0.61, 0.59, 0.84), moved = new(0.4, 0.61, 0.59, 0.84);
        Assert.Equal("otomatik ekran yazısı: 1 alan (x 0,59-0,84 y 0,36-0,61)", log.Line(1, false, false, 0, [new(card)]));
        Assert.Null(log.Line(1, false, false, 9_000, [new(moved)]));
        Assert.Equal("otomatik ekran yazısı: 1 alan (x 0,59-0,84 y 0,36-0,61, solda 3 ret), reddedilmiş karo 5",
            log.Line(1, false, false, 10_000, [new(card, 3)], 5));
    }

    /// <summary>Gerçek karelerle: kart değiştikten 300 ms sonra gelen ret günlüğe yazılıyor.</summary>
    [Fact]
    public void LateRejectIsLogged()
    {
        var frames = new[] { "dimez", "casa" }.Select(name => Jpeg.Load(Path.Combine(FramesDirectory(), $"gta6-1717-kart-{name}.jpg"))).ToArray();
        var log = new List<string>();
        var detector = new ScreenTextDetector { OnLog = log.Add };
        var subtitle = new CropRegion(0.72, 0.97, 0.14, 0.86);
        string[] card = [];
        for (var now = 0; now <= 2_500; now += 100)
        {
            detector.Sample(frames[now <= 1_500 ? 0 : 1], now, [subtitle], subtitle);
            if (now == 1_500)
                card = [.. detector.Areas.Where(area => area.Region.Left > 0.4 && area.Region.Right < 0.9 && area.Region.Bottom < 0.7).Select(area => area.Id)];
            if (now == 1_800) foreach (var id in card) detector.Reject(id);
        }
        Assert.NotEmpty(card);
        Assert.Contains(log, line => line.StartsWith("otomatik alan x ") && line.Contains("reddedildi, son 1 sn'de değişen karo"));
        Assert.Contains(log, line => line.StartsWith("otomatik ekran yazısı: ") && line.Contains(" alan") && line.Contains("(x 0,"));
    }

    private static string FramesDirectory([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "..", "testdata", "frames"));
}
