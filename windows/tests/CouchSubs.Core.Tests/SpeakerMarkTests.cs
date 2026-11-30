// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Satır başındaki konuşma işaretinin okunuşu ("II Let's go.") atılır, aynı repliğin iki okunuşu (işaretli/işaretsiz,
/// adlı/adsız) birbirinin yerine geçip TV'de sürekli yeniden çizilmez (GitHub #1443, GTA 6). Kurallar ortak deneme
/// dosyasından (core/Tests/CouchSubsCoreTests/Fixtures/speaker-mark.json; Mac SpeakerMarkTests.swift ve Android
/// SpeakerMarkTest.kt aynı dosyayı okur).
/// </summary>
public class SpeakerMarkTests
{
    private static JsonElement Vectors(string name)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("speaker-mark.json")));
        return fixture.RootElement.GetProperty(name).Clone();
    }

    [Fact]
    public void CleanDropsLeadingMark()
    {
        foreach (var vector in Vectors("clean").EnumerateArray())
            Assert.Equal(vector.GetProperty("out").GetString(), OcrNoise.Clean(vector.GetProperty("in").GetString()!));
    }

    [Fact]
    public void JoinedRowDropsLeadingMark()
    {
        foreach (var vector in Vectors("joined").EnumerateArray())
            Assert.Equal(vector.GetProperty("out").GetString(), OcrNoise.WithoutLeadingMark(vector.GetProperty("in").GetString()!));
    }

    [Fact]
    public void JoiningRowsKeepsMarkOutOfSentence()
    {
        var reading = new Reading([new TextLine("II", new TextBox(0.10, 0.80, 0.12, 0.85)),
                                   new TextLine("Let's go.", new TextBox(0.13, 0.80, 0.30, 0.85))]);
        Assert.Equal(["Let's go."], reading.WithoutOcrNoise().JoiningRows().WithoutLeadingMarks().Lines.Select(line => line.Text));
    }

    [Fact]
    public void PoolRejectsMarkedLine()
    {
        foreach (var vector in Vectors("pool").EnumerateArray())
        {
            var text = vector.GetProperty("text").GetString()!;
            Assert.True(LinePool.Accepts(text) == vector.GetProperty("accepts").GetBoolean(), text);
        }
    }

    [Fact]
    public void VariantsDoNotReplaceEachOther()
    {
        foreach (var vector in Vectors("stabilizer").EnumerateArray())
        {
            long time = 0;
            var stabilizer = new SubtitleStabilizer(clock: () => time);
            var actions = new List<string>();
            foreach (var read in vector.GetProperty("reads").EnumerateArray())
            {
                var action = stabilizer.Feed(read.GetString()!);
                if (action.Kind != StabilizerKind.None) actions.Add($"{action.Kind.ToString().ToLowerInvariant()}: {action.Text}");
                time += 100;
            }
            Assert.True(vector.GetProperty("actions").EnumerateArray().Select(item => item.GetString()!).SequenceEqual(actions),
                vector.GetProperty("name").GetString() + ": " + string.Join(" | ", actions));
        }
    }
}
