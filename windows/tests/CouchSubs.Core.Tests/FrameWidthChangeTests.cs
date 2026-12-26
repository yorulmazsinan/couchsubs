// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.CompilerServices;
using System.Text.Json;
using CouchSubs.Core;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Xbox karesinin genişliği çeviri sürerken değişir (1280, 1600, 1920; #1958, XboxFrameWidth). Aynı görüntü başka boyda
/// gelince gösterilen çeviriler kalkmamalı, açık telefon kapanmamalı. Gerçek kareler (testdata/frames).
/// </summary>
public class FrameWidthChangeTests
{
    private static string Directory([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "..", "testdata", "frames"));

    private static Frame At(Frame frame, int width) => width == frame.Width ? frame : frame.Resized(width, width * 9 / 16);

    [Fact]
    public void TranslatedTextStaysWhenTheFrameGrowsOrShrinks()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Directory(), "frames.json")));
        var checkedBoxes = 0;
        foreach (var entry in manifest.RootElement.GetProperty("frames").EnumerateArray())
        {
            if (entry.GetProperty("id").GetString() is not ("gta6-14-iki-satir" or "gta6-08-jason" or "rdr2-01" or "elden-01")
                || !entry.TryGetProperty("subtitleBox", out var box)) continue;
            var full = Jpeg.Load(Path.Combine(Directory(), entry.GetProperty("file").GetString()!));
            var b = box.EnumerateArray().Select(v => v.GetDouble()).ToArray();
            var item = new ScreenTranslation.Item("x", "TR x", new TextBox(b[0], b[1], b[2], b[3]), 0.04)
            {
                Style = new PhoneTextStyle("#1E1E1E", "#E6E6E6"),
                Look = new TextLook(false, false, "left", true, true),
            };
            Assert.True(ScreenPresence.Tracks(item));
            var presence = new ScreenPresence();
            long time = 0;
            foreach (var width in new[] { 1280, 1280, 1600, 1600, 1920, 1920, 1280, 1280 })
            {
                var frame = At(full, width);
                Assert.True(presence.Visible([item], area => ScreenPresence.Patch(frame, area), time += 100)[0], $"{entry.GetProperty("id")} {width}");
            }
            checkedBoxes++;
        }
        Assert.True(checkedBoxes >= 3, $"{checkedBoxes}");
    }

    [Theory]
    [InlineData("gta6-telefon-sohbet-1.jpg")]
    [InlineData("gta6-telefon-ana-1.jpg")]
    public void OpenPhoneStaysOpenWhenTheFrameGrowsOrShrinks(string file)
    {
        var full = Jpeg.Load(Path.Combine(Directory(), file));
        var tracker = new GamePhoneTracker();
        long now = 0;
        CropRegion? open = null;
        foreach (var width in new[] { 1280, 1280, 1280, 1600, 1600, 1920, 1920, 1280, 1280 })
        {
            Assert.True(tracker.TrySample(At(full, width), now += 400, out var visible));
            if (now <= 800) continue;
            Assert.True(visible is not null, $"{file} {width} ({now} ms)");
            if (open is { } before)
            {
                Assert.InRange(visible!.Left, before.Left - 0.02, before.Left + 0.02);
                Assert.InRange(visible.Right, before.Right - 0.02, before.Right + 0.02);
            }
            open = visible;
        }
    }
}
