// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Görev satırı ilk okunuşundan altyazıdan ayrıdır; yarım ve bozuk okunuşları yeni altyazı olmaz (GitHub #1978). Kurallar ortak
/// deneme dosyasından (core/Tests/CouchSubsCoreTests/Fixtures/mission-reads.json; Mac/iPhone MissionReadsTests.swift ve Android
/// MissionReadsTest.kt aynı dosyayı okur).
/// </summary>
public class MissionReadsTests
{
    private sealed class StepReader : ITextReader
    {
        public Reading Current { get; set; } = Reading.Empty;
        public string Read(Frame image) => Current.Text;
        public Reading ReadLines(Frame image, bool deep) => Current;
    }

    private static JsonDocument Fixture() => JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("mission-reads.json")));

    private static List<string> Strings(JsonElement value) => [.. value.EnumerateArray().Select(item => item.GetString()!)];

    [Fact]
    public void ObjectiveShape()
    {
        using var fixture = Fixture();
        foreach (var vector in fixture.RootElement.GetProperty("opens").EnumerateArray())
        {
            var text = vector.GetProperty("text").GetString()!;
            Assert.True(vector.GetProperty("opens").GetBoolean() == MissionLine.OpensObjective(text), text);
        }
    }

    [Fact]
    public void BoxOnlyMovesToFullerReads()
    {
        using var fixture = Fixture();
        foreach (var vector in fixture.RootElement.GetProperty("box").EnumerateArray())
        {
            var shown = new List<string>();
            foreach (var read in Strings(vector.GetProperty("reads")))
                if (read != shown.LastOrDefault() && MissionLine.Updates(shown.LastOrDefault() ?? "", read)) shown.Add(read);
            Assert.Equal(Strings(vector.GetProperty("shown")), shown);
        }
    }

    /// <summary>Çevirisi aslına benzemeyen çevirmen ("aslıyla aynı" süzgecine takılmasın).</summary>
    private sealed class Numbered : ITextTranslator
    {
        public List<string> Requested { get; } = [];
        public Task<string> TranslateAsync(string text, CancellationToken cancellationToken = default)
        {
            Requested.Add(text);
            return Task.FromResult($"Çeviri {Requested.Count} hazır");
        }
    }

    private sealed class Regions : IRegionSender
    {
        public void SendRegion(string id, string text, TextBox? box, double? lineHeight = null) { }
        public void ClearRegions() { }
    }

    /// <summary>
    /// Aynı okumalar görev kutusunun okuyucusundan (RegionWatcher) geçer: her okunuş yedi kez okunur (kararlı; benzer yeni görev HoldLimit tur bekler), satır boyu oynar
    /// (aynı yazı dünya yazısı sayılıp atılmamalı). Yalnız gösterilenler için çeviri istenir.
    /// </summary>
    [Fact]
    public async Task BoxThroughTheWatcher()
    {
        using var fixture = Fixture();
        foreach (var vector in fixture.RootElement.GetProperty("box").EnumerateArray())
        {
            var reader = new StepReader();
            var translator = new Numbered();
            long clock = 0;
            var watcher = new RegionWatcher(reader, translator, new Regions(), clock: () => clock);
            var area = new WatchedArea(MissionLine.AreaId, "Mission", new CropRegion(0.93, 0.98, 0.35, 0.65)) { Auto = true };
            var reads = Strings(vector.GetProperty("reads"));
            for (var index = 0; index < reads.Count; index++)
            {
                var height = index % 2 == 0 ? 0.5 : 0.7;
                reader.Current = new Reading([new TextLine(reads[index], new TextBox(0.1, 0.2, 0.9, 0.2 + height))]);
                for (var pass = 0; pass < 7; pass++)
                {
                    var frame = Frame.Blank(640, 360);
                    Array.Fill(frame.Pixels, (byte)(40 + (((index * 7) + pass) % 5 * 45)));
                    await watcher.PassAsync(frame, [area]);
                    clock += 500;
                }
            }
            Assert.Equal(Strings(vector.GetProperty("shown")), translator.Requested);
        }
    }

    /// <summary>
    /// Günlükteki sıralar hattan geçer: her adımdaki satırlar bir sonraki adıma dek 100 ms arayla okunur. Görev altyazının
    /// yankısı da sayılmaz (SubtitleEcho görev kutusunun okumasından atardı).
    /// </summary>
    [Fact]
    public async Task SequencesThroughThePipeline()
    {
        using var fixture = Fixture();
        foreach (var sequence in fixture.RootElement.GetProperty("sequences").EnumerateArray())
        {
            var name = sequence.GetProperty("name").GetString()!;
            var steps = sequence.GetProperty("steps").EnumerateArray().Select(step => (At: step.GetProperty("at").GetInt64(),
                Reading: new Reading([.. step.GetProperty("lines").EnumerateArray().Select(line =>
                {
                    var box = line.GetProperty("box");
                    return new TextLine(line.GetProperty("text").GetString()!,
                        new TextBox(box[0].GetDouble(), box[1].GetDouble(), box[2].GetDouble(), box[3].GetDouble()));
                })]))).ToList();
            bool? mission = sequence.GetProperty("mission").ValueKind == JsonValueKind.Null ? null : sequence.GetProperty("mission").GetBoolean();
            long clock = 0;
            var reader = new StepReader();
            var translator = new FakeTranslator();
            var echo = new SubtitleEcho(() => clock);
            var pipeline = new SubtitlePipeline(reader, translator, new FakeSender(), clock: () => clock)
                { PackWait = 0, CleanWait = 0, Echo = echo };
            var regions = new List<CropRegion?>();
            pipeline.MissionChanged += regions.Add;
            for (var end = steps[^1].At + 6000; clock < end; clock += 100)
            {
                reader.Current = steps.Last(step => step.At <= clock).Reading;
                await pipeline.ProcessAsync(Frame.Blank(64, 64), new CropRegion(0, 1, 0, 1));
                await pipeline.WaitForTranslationsAsync();
                if (mission == true)
                    foreach (var line in reader.Current.Lines.Where(line => line.Box!.Value.Top > 0.94))
                        Assert.False(echo.IsEcho(line.Text), $"{name}: {line.Text}");
            }
            var requested = translator.Requested.Select(SpeakerPrefix.WithoutNames).ToList();
            Assert.True(Strings(sequence.GetProperty("requested")).SequenceEqual(requested), $"{name}: {string.Join(" | ", requested)}");
            if (mission is null) continue;
            Assert.True(mission == regions.Any(region => region is not null), name);
            // Görev kalkınca bölgesi de kalkar.
            Assert.Null(regions.LastOrDefault());
        }
    }
}
