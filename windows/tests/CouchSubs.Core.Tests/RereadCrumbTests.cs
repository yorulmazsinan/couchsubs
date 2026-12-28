// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Az önce gösterilen satırın sonuna kırıntı okunmuş hali yeni satır sayılmaz (GitHub #1978). Kurallar ortak deneme dosyasından
/// (core/Tests/CouchSubsCoreTests/Fixtures/reread-crumb.json; Mac/iPhone RereadCrumbTests.swift ve Android RereadCrumbTest.kt
/// aynı dosyayı okur).
/// </summary>
public class RereadCrumbTests
{
    private sealed class StepReader : ITextReader
    {
        public Reading Current { get; set; } = Reading.Empty;
        public string Read(Frame image) => Current.Text;
        public Reading ReadLines(Frame image, bool deep) => Current;
    }

    private static JsonDocument Fixture() => JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("reread-crumb.json")));

    private static List<string> Strings(JsonElement value) => [.. value.EnumerateArray().Select(item => item.GetString()!)];

    [Fact]
    public void SharedCases()
    {
        using var fixture = Fixture();
        foreach (var vector in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            long clock = 0;
            var english = !vector.TryGetProperty("english", out var value) || value.GetBoolean();
            var stabilizer = new SubtitleStabilizer(clock: () => clock, english: english);
            foreach (var line in Strings(vector.GetProperty("shown")))
            {
                clock += 500;
                stabilizer.Feed(line);
                stabilizer.Feed(line);
            }
            clock += vector.GetProperty("after").GetInt32();
            Assert.True(vector.GetProperty("crumb").GetBoolean() == stabilizer.HasRereadCrumb(vector.GetProperty("read").GetString()!),
                vector.GetProperty("name").GetString());
        }
    }

    [Fact]
    public void LastTokenIsDropped()
    {
        TextBox place = new(0.3, 0.8, 0.7, 0.84), below = new(0.4, 0.86, 0.6, 0.9);
        Assert.Equal([new TextLine("Get down!", place)], new Reading([new TextLine("Get down! 71", place)]).WithoutLastToken().Lines);
        Assert.Equal([new TextLine("Get down!", place)],
            new Reading([new TextLine("Get down!", place), new TextLine("71", below)]).WithoutLastToken().Lines);
        Assert.Empty(Reading.Empty.WithoutLastToken().Lines);
    }

    /// <summary>Günlükteki sıralar hattan geçer: her adımdaki satırlar bir sonraki adıma dek 100 ms arayla okunur.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SequencesThroughThePipeline(bool hold)
    {
        using var fixture = Fixture();
        foreach (var sequence in fixture.RootElement.GetProperty("sequences").EnumerateArray())
        {
            var steps = sequence.GetProperty("steps").EnumerateArray().Select(step => (At: step.GetProperty("at").GetInt64(),
                Reading: new Reading([.. step.GetProperty("lines").EnumerateArray().Select(line =>
                {
                    var box = line.GetProperty("box");
                    return new TextLine(line.GetProperty("text").GetString()!,
                        new TextBox(box[0].GetDouble(), box[1].GetDouble(), box[2].GetDouble(), box[3].GetDouble()));
                })]))).ToList();
            long clock = 0;
            var reader = new StepReader();
            var translator = new FakeTranslator();
            var pipeline = new SubtitlePipeline(reader, translator, new FakeSender(), clock: () => clock) { HoldWithoutPacks = hold };
            for (var end = steps[^1].At + 2000; clock < end; clock += 100)
            {
                reader.Current = steps.Last(step => step.At <= clock).Reading;
                await pipeline.ProcessAsync(Frame.Blank(64, 64), new CropRegion(0, 1, 0, 1));
                await pipeline.WaitForTranslationsAsync();
            }
            Assert.True(Strings(sequence.GetProperty("requested")).SequenceEqual(translator.Requested),
                $"{sequence.GetProperty("name").GetString()}: {string.Join(" | ", translator.Requested)}");
        }
    }
}
