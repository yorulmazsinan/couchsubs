// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using CouchSubs.Core;

namespace CouchSubs.Core.Tests;

/// <summary>
/// #1862 (CS-XHEUAW, Android beta.137, karanlık oda): elde duran GTA 6 telefonunun çevirisi birkaç saniyede bir gidip
/// geliyordu; arama telefonu buluyor ama kısa ölçüyor, başka yerdeymiş gibi sayılıp kapatılıyordu. Ortak deneme dosyası
/// core/Tests/CouchSubsCoreTests/Fixtures/phone-measure.json (Mac/iPhone PhoneMeasureTests.swift, Android
/// PhoneMeasureTest.kt aynı durumları koşar).
/// </summary>
public class PhoneMeasureTests
{
    private static JsonElement Vectors() => JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("phone-measure.json"))).RootElement;

    private static double[] Doubles(JsonElement value) => [.. value.EnumerateArray().Select(item => item.GetDouble())];
    private static GamePhoneGeometry.Pose? Pose(JsonElement item, string key)
    {
        if (!item.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        var v = Doubles(value);
        return new GamePhoneGeometry.Pose(v[0], v[1], v[2], v[3]);
    }
    private static int? Number(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetInt32() : null;
    private static IEnumerable<string> Texts(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) ? value.EnumerateArray().Select(text => text.GetString()!) : [];
    private static Dictionary<string, double[]> Scenes(JsonElement vectors) =>
        vectors.GetProperty("scenes").EnumerateObject().ToDictionary(scene => scene.Name, scene => Doubles(scene.Value));

    [Fact]
    public void ShortMeasureIsInsideThePhone()
    {
        foreach (var item in Vectors().GetProperty("within").EnumerateArray())
            Assert.True(GamePhoneGeometry.Within(Pose(item, "inner")!.Value, Pose(item, "outer")!.Value)
                        == item.GetProperty("within").GetBoolean(), item.GetProperty("name").GetString());
    }

    [Fact]
    public void SceneLikeness()
    {
        var vectors = Vectors();
        var scenes = Scenes(vectors);
        foreach (var item in vectors.GetProperty("likeness").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString();
            var recorded = scenes[item.GetProperty("recorded").GetString()!];
            var current = scenes[item.GetProperty("current").GetString()!];
            var expected = item.GetProperty("likeness").GetString()!;
            Assert.True(PhoneScene.Compare(recorded, current).ToString().Equals(expected, StringComparison.OrdinalIgnoreCase), name);
            Assert.True(PhoneScene.Same(recorded, current) == (expected != "different"), name);
            Assert.True(Math.Abs(PhoneScene.Correlation(recorded, current) - item.GetProperty("correlation").GetDouble()) < .001, name);
        }
    }

    /// <summary>İzleyici: kısa ölçü telefonu kapatmaz ve yerini bozmaz, telefon indirilince her zamanki sürede kapanır.</summary>
    [Fact]
    public void ShortMeasureNeverClosesAPhoneStandingStill()
    {
        foreach (var sequence in Vectors().GetProperty("sequences").EnumerateArray())
        {
            var name = sequence.GetProperty("name").GetString();
            (GamePhoneGeometry.Pose, bool)? next = null;
            var tracker = new GamePhoneTracker(_ => next, glows: false) { Scenes = true };
            var log = new List<string>();
            tracker.Log = log.Add;
            int? opened = null, closed = null, reopened = null;
            bool? gone = null;
            CropRegion? visible = null;
            var index = 0;
            foreach (var sample in sequence.GetProperty("samples").EnumerateArray())
            {
                var frame = GamePhoneFirstSightingTests.Load(sample.GetProperty("frame").GetString()!, "none",
                    sample.TryGetProperty("cover", out var cover) ? Doubles(cover) : null);
                next = Pose(sample, "pose") is { } pose ? (pose, !sample.TryGetProperty("strict", out var strict) || strict.GetBoolean()) : null;
                tracker.TrySample(frame, sample.GetProperty("t").GetInt64(), out visible);
                if (visible is not null)
                {
                    if (opened is null) opened = index;
                    else if (closed is not null) reopened ??= index;
                }
                else if (opened is not null && closed is null)
                {
                    closed = index;
                    gone = tracker.Gone;
                }
                index++;
            }
            var text = string.Join('\n', log);
            Assert.True(opened == Number(sequence, "opensAt"), $"{name}: açılış {opened}\n{text}");
            Assert.True(closed == Number(sequence, "closesAt"), $"{name}: kapanış {closed}\n{text}");
            Assert.True(reopened == Number(sequence, "reopensAt"), $"{name}: yeniden açılış {reopened}\n{text}");
            if (sequence.TryGetProperty("gone", out var expected)) Assert.True(gone == expected.GetBoolean(), $"{name}: gone");
            Assert.True(Equals(visible, Pose(sequence, "pose")?.Bounds), $"{name}: gösterilen yer");
            foreach (var part in Texts(sequence, "log")) Assert.True(text.Contains(part), $"{name}: günlükte yok: {part}\n{text}");
            foreach (var part in Texts(sequence, "noLog")) Assert.False(text.Contains(part), $"{name}: günlükte var: {part}\n{text}");
        }
    }

    /// <summary>Altyazı hattının kendi takibi izleyiciyle aynı karara bağlı: telefonun satırları altyazıya sızmaz.</summary>
    [Fact]
    public void SubtitlePipelineKeepsThePhoneByItsScene()
    {
        var vectors = Vectors();
        var scenes = Scenes(vectors);
        foreach (var sequence in vectors.GetProperty("keeper").EnumerateArray())
        {
            var name = sequence.GetProperty("name").GetString();
            var keeper = new PhoneSceneKeeper();
            ScreenPhoneCard.Handset? shown = null;
            var misses = 0;
            long t = 0;
            var step = 0;
            foreach (var item in sequence.GetProperty("steps").EnumerateArray())
            {
                var found = Pose(item, "found") is { } pose ? new ScreenPhoneCard.Handset(pose, 16.0 / 9) : null;
                var measured = scenes[item.GetProperty("scene").GetString()!];
                for (var i = 0; i < (Number(item, "repeat") ?? 1); i++, t += GamePhoneTracker.IntervalMs)
                {
                    var scene = keeper.Observe(found?.Pose, shown?.Pose, t, _ => measured);
                    shown = SubtitlePipeline.HeldPhone(scene.Misread ? shown : found, shown, ref misses, scene.Holds);
                    step++;
                    Assert.True((shown is not null) == item.GetProperty("open").GetBoolean(), $"{name}: {step}. arama");
                    Assert.True(Equals(shown?.Pose, Pose(item, "pose")), $"{name}: {step}. arama, yer");
                }
            }
        }
    }

    [Fact]
    public void UnchangedPictureWaitsLongerBeforeAnEmptyReadingClearsIt()
    {
        foreach (var item in Vectors().GetProperty("empties").EnumerateArray())
            Assert.Equal(item.GetProperty("turns").GetInt32(), PhoneSteady.EmptyTurns(
                item.GetProperty("likeness").GetString() is { } text ? Enum.Parse<PhoneScene.Likeness>(text, ignoreCase: true) : null));
    }

    [Fact]
    public void CloseAndReopenLinesSayWhy()
    {
        var vectors = Vectors();
        foreach (var item in vectors.GetProperty("closed").EnumerateArray())
            Assert.Equal(item.GetProperty("text").GetString(), PhoneTrace.ClosedAfter(item.GetProperty("ms").GetInt64(),
                item.GetProperty("misses").GetInt32(), item.GetProperty("strays").GetInt32(), item.GetProperty("shift").GetDouble(),
                item.GetProperty("scene").ValueKind == JsonValueKind.Null ? null : item.GetProperty("scene").GetDouble()));
        foreach (var item in vectors.GetProperty("reopened").EnumerateArray())
            Assert.Equal(item.GetProperty("text").GetString(), PhoneTrace.Reopened(item.GetProperty("ms").GetInt64(), item.GetProperty("count").GetInt32()));
        foreach (var item in vectors.GetProperty("misread").EnumerateArray())
            Assert.Equal(item.GetProperty("text").GetString(), PhoneTrace.Misread(item.GetProperty("share").GetDouble()));
    }
}
