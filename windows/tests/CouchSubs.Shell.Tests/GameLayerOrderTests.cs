// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.CompilerServices;
using System.Text.Json;

namespace CouchSubs.Shell.Tests;

/// <summary>
/// Oyun penceresinin üstündeki yerinde çeviri katmanı (CS-BZR3ZC): ne zaman her zaman üstte, günlük satırları. Ortak
/// vakalar core/Tests/CouchSubsCoreTests/Fixtures/game-layer.json (Mac GameLayerOrderTests). Gerçek pencerelerle Z sırası
/// CouchSubs.App.Tests/GameWindowOverlayTests.
/// </summary>
public class GameLayerOrderTests
{
    private static JsonElement Fixture([CallerFilePath] string source = "") => JsonDocument.Parse(File.ReadAllText(
        Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "..", "core", "Tests", "CouchSubsCoreTests", "Fixtures", "game-layer.json"))).RootElement;

    private static bool Bool(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.GetBoolean();
    private static T Case<T>(JsonElement item, string name) where T : struct, Enum =>
        item.TryGetProperty(name, out var value) ? Enum.Parse<T>(value.GetString()!, ignoreCase: true) : default;
    private static PixelRect Rect(JsonElement item) => new(item[0].GetInt32(), item[1].GetInt32(), item[2].GetInt32(), item[3].GetInt32());
    private static (int, int) Size(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? (value[0].GetInt32(), value[1].GetInt32()) : default;

    private static GameLayerState State(JsonElement item) => new()
    {
        Reason = Case<GameLayerReason>(item, "reason"),
        Items = item.TryGetProperty("items", out var items) ? items.GetInt32() : 0,
        Foreground = Case<GameLayerForeground>(item, "foreground"),
        GameFullScreen = Bool(item, "gameFullScreen"),
        GameTopmost = Bool(item, "gameTopmost"),
        LayerTopmost = Bool(item, "layerTopmost"),
        LayerAbove = Bool(item, "layerAbove"),
        Frame = Size(item, "frame"),
        Window = Size(item, "window"),
        Layer = item.TryGetProperty("layer", out var layer) ? Rect(layer) : null,
        Target = item.TryGetProperty("target", out var target) ? Rect(target) : null,
    };

    [Fact]
    public void LayerIsAlwaysOnTopOnlyWhileTheGameIsInFront()
    {
        foreach (var item in Fixture().GetProperty("front").EnumerateArray())
            Assert.True(Bool(item, "expect") == GameLayerOrder.Front(Case<GameLayerForeground>(item, "foreground"), Bool(item, "covers"),
                Bool(item, "previous")), item.GetProperty("name").GetString());
        foreach (var item in Fixture().GetProperty("covers").EnumerateArray())
            Assert.True(Bool(item, "expect") == GameLayerOrder.Covers(Rect(item.GetProperty("game")), Rect(item.GetProperty("other"))),
                item.GetProperty("name").GetString());
    }

    [Fact]
    public void MisplacedLayerIsNoticed()
    {
        foreach (var item in Fixture().GetProperty("place").EnumerateArray())
            Assert.True(Bool(item, "expect") == GameLayerOrder.InPlace(Rect(item.GetProperty("layer")), Rect(item.GetProperty("target"))),
                item.GetProperty("name").GetString());
        // Yalnız Windows: pencereyi Windows gizliyor, içerik pencere boyuna gelmemiş.
        Assert.EndsWith("; katmanı Windows gizliyor; içeriği 16x9", new GameLayerState { Items = 1, LayerCloaked = true, Content = (16, 9) }.Line);
    }

    [Fact]
    public void LogSaysWhyTheLayerIsNotVisible()
    {
        foreach (var item in Fixture().GetProperty("lines").EnumerateArray())
            Assert.Equal(item.GetProperty("line").GetString(), State(item.GetProperty("state")).Line);
        var log = new GameLayerLog();
        foreach (var item in Fixture().GetProperty("log").EnumerateArray())
        {
            var state = State(item.GetProperty("state"));
            Assert.Equal(Bool(item, "written") ? state.Line : null, log.Next(state, item.GetProperty("at").GetInt64()));
        }
        log.Reset();
        Assert.NotNull(log.Next(new GameLayerState { Reason = GameLayerReason.Nothing }, 40_001));
    }

    [Fact]
    public void SessionLineSaysWhereTheSubtitlesAre()
    {
        foreach (var item in Fixture().GetProperty("output").EnumerateArray())
            Assert.Equal(item.GetProperty("line").GetString(), SessionSummary.Output(new UserSettings
            {
                Output = Case<SubtitleOutput>(item, "output"), InPlaceOverGameWindow = Bool(item, "over"),
            }));
    }

    [Fact]
    public void ReasonFollowsTheWindowProbe()
    {
        var screen = new PixelRect(0, 0, 1920, 1080);
        var probe = new GameWindowProbe(true, true, false, false, screen, screen, 1920, 1080);
        Assert.Equal(GameLayerReason.None, GameWindowPlacement.Reason(probe));
        Assert.Equal(GameLayerReason.Closed, GameWindowPlacement.Reason(probe with { Exists = false }));
        Assert.Equal(GameLayerReason.Hidden, GameWindowPlacement.Reason(probe with { Visible = false }));
        Assert.Equal(GameLayerReason.Minimized, GameWindowPlacement.Reason(probe with { Minimized = true }));
        Assert.Equal(GameLayerReason.OtherDesktop, GameWindowPlacement.Reason(probe with { Cloaked = true }));
        Assert.Equal(GameLayerReason.Shape, GameWindowPlacement.Reason(probe with { FrameWidth = 1600, FrameHeight = 992 }));
    }
}
