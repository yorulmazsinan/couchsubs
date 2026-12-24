// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using CouchSubs.Core;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Okunan pencerede oyunun görüntü alanı (<see cref="WindowPicture"/>, CS-BZR3ZC); ortak deneme dosyası window-picture.json
/// (Mac WindowPictureTests.swift). Desenler iki platformda aynı kurala göre üretilir.
/// </summary>
public class WindowPictureTests
{
    private const int Width = WindowPicture.Columns * WindowPicture.Samples, Height = WindowPicture.Rows * WindowPicture.Samples;

    private static JsonElement Fixture() =>
        JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("window-picture.json"))).RootElement;

    private static int[]? Cells(JsonElement step, string name) =>
        step.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? [.. value.EnumerateArray().Select(v => v.GetInt32())] : null;

    private static bool Holds(int[]? cells, int column, int row) =>
        cells is not null && column >= cells[0] && row >= cells[1] && column < cells[2] && row < cells[3];

    private static byte[] Points(int[] game, int[]? numbers, int panel, int beat, int clock)
    {
        var points = new byte[Width * Height];
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                int column = x / WindowPicture.Samples, row = y / WindowPicture.Samples;
                points[y * Width + x] = (byte)(Holds(game, column, row) ? (x * 7 + y * 13 + beat * 97) % 200 + 20
                    : Holds(numbers, column, row) ? (x * 11 + y * 5 + clock * 71) % 180 + 30
                    : (x * 5 + y * 3 + panel * 60) % 120 + 60);
            }
        return points;
    }

    private static CropRegion? Region(int[]? cells) => cells is null ? null
        : new CropRegion((double)cells[1] / WindowPicture.Rows, (double)cells[3] / WindowPicture.Rows,
                         (double)cells[0] / WindowPicture.Columns, (double)cells[2] / WindowPicture.Columns);

    [Fact]
    public void SharedScenarios()
    {
        foreach (var scenario in Fixture().GetProperty("scenarios").EnumerateArray())
        {
            var name = scenario.GetProperty("name").GetString();
            var picture = new WindowPicture();
            int clock = 0, beat = 0, number = 0;
            foreach (var step in scenario.GetProperty("steps").EnumerateArray())
            {
                var size = Cells(step, "size")!;
                CropRegion? region = null;
                for (var i = 0; i < step.GetProperty("samples").GetInt32(); i++)
                {
                    clock++;
                    if (step.GetProperty("moves").GetBoolean()) beat++;
                    region = picture.Observe(Points(Cells(step, "game")!, Cells(step, "numbers"), step.GetProperty("panel").GetInt32(), beat, clock),
                                             size[0], size[1], clock * WindowPicture.SampleIntervalMs);
                }
                Assert.True(Region(Cells(step, "expect")) == region, $"{name}, adım {number}: {region}");
                Assert.Equal(region, picture.Region);
                number++;
            }
        }
    }

    [Fact]
    public void LinesOutsideThePictureAreDropped()
    {
        var data = Fixture().GetProperty("inside");
        var place = data.GetProperty("area");
        var area = new CropRegion(place.GetProperty("top").GetDouble(), place.GetProperty("bottom").GetDouble(),
                                  place.GetProperty("left").GetDouble(), place.GetProperty("right").GetDouble());
        var lines = data.GetProperty("lines").EnumerateArray().Select(line =>
        {
            TextBox? box = line.TryGetProperty("box", out var b)
                ? new TextBox(b[0].GetDouble(), b[1].GetDouble(), b[2].GetDouble(), b[3].GetDouble()) : null;
            return (Line: new TextLine(line.GetProperty("text").GetString()!, box), Kept: line.GetProperty("kept").GetBoolean());
        }).ToList();
        var reading = new Reading(lines.Select(line => line.Line));
        var (kept, dropped) = WindowPicture.Inside(reading, area, Region(Cells(data, "picture")));
        Assert.Equal(lines.Where(line => line.Kept).Select(line => line.Line.Text), kept.Lines.Select(line => line.Text));
        Assert.Equal(lines.Count(line => !line.Kept), dropped);
        // Yer bilinmiyorsa okuma olduğu gibi kalır.
        Assert.Same(reading, WindowPicture.Inside(reading, area, null).Kept);
        Assert.Empty(WindowPicture.Outside(null));
    }

    /// <summary>Gerçek kareden örnekleme: pencere paneli ve oynayan görüntü, saniyede 10 kareyle (örnek 250 ms'de bir).</summary>
    [Fact]
    public void FindsThePictureFromFrames()
    {
        var picture = new WindowPicture();
        List<string> log = [];
        picture.Log = log.Add;
        CropRegion? region = null;
        for (var i = 0; i < 25; i++) region = picture.Observe(Window(i), i * 100);
        Assert.NotNull(region);
        Assert.InRange(region.Left, 0.01, 0.05);
        Assert.InRange(region.Right, 0.75, 0.79);
        Assert.InRange(region.Top, 0.08, 0.12);
        Assert.InRange(region.Bottom, 0.76, 0.80);
        Assert.Single(log);
        // Yeni oturum aynı pencerede: ilk karede hatırlanır.
        picture.Restart();
        Assert.Null(picture.Region);
        Assert.Equal(region, picture.Observe(Window(24), 60_000));
        Assert.Equal(2, log.Count);
    }

    /// <summary>1600x992 pencere: 1186x667 görüntü (40, 100), kalanı sabit panel.</summary>
    private static Frame Window(int beat)
    {
        const int width = 1600, height = 992;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var game = x is >= 40 and < 1226 && y is >= 100 and < 767;
                var value = (byte)(game ? ((x / 40 + y / 40) * 37 + beat * 45) % 256 : (x / 90 + y / 30) % 2 == 0 ? 40 : 70);
                var p = (y * width + x) * 4;
                (pixels[p], pixels[p + 1], pixels[p + 2], pixels[p + 3]) = (value, value, value, 255);
            }
        return new Frame(pixels, width, height, width * 4);
    }
}
