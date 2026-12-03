// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;

namespace CouchSubs.Core.Tests;

/// <summary>
/// Yazı tanımanın altyazıda yaptığı iki okuma hatası (GTA 6): Latin satırda tek tük Kiril/Yunan harf ve iki kez okunan
/// konuşan adı. Kurallar ortak deneme dosyasından (core/Tests/CouchSubsCoreTests/Fixtures/ocr-misreads.json; Mac
/// OcrMisreadTests.swift ve Android OcrMisreadTest.kt aynı dosyayı okur).
/// </summary>
public class OcrMisreadTests
{
    private static JsonElement Vectors(string name)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("ocr-misreads.json")));
        return fixture.RootElement.GetProperty(name).Clone();
    }

    [Fact]
    public void StrayLookalikeLettersBecomeLatin()
    {
        foreach (var vector in Vectors("latin").EnumerateArray())
            Assert.Equal(vector.GetProperty("out").GetString(), LatinLookalikes.Fold(vector.GetProperty("in").GetString()!));
    }

    /// <summary>Yazı tanımanın harf hataları (#1576 beta.121): sondaki ünlemin kesme okunuşu, "VV", "-r HE", bölünmüş "Y o".</summary>
    [Fact]
    public void LetterMisreadsAreRepaired()
    {
        foreach (var vector in Vectors("letters").EnumerateArray())
            Assert.Equal(vector.GetProperty("out").GetString(), OcrLetters.Repair(vector.GetProperty("in").GetString()!));
    }

    /// <summary>Ekran yazısında yalnız harf karışmaları düzelir (#1576 Mortal Shell II "NFW WEAPON ACQUIRED"); ünlem kuralı altyazıya özgü.</summary>
    [Fact]
    public void ScreenTextGetsOnlyLetterRepairs()
    {
        Assert.Equal("NEW WEAPON ACQUIRED", OcrLetters.RepairCaps("NFW WEAPON ACQUIRED"));
        Assert.Equal("YOU'RE NOT READY", OcrLetters.RepairCaps("YOU RE NOT READY"));
        Assert.Equal("Smash 'n' Grabs", OcrLetters.RepairCaps("Smash 'n' Grabs"));
        Assert.Equal("Watch your hands'", OcrLetters.RepairCaps("Watch your hands'"));
    }

    [Fact]
    public void RepeatedSpeakerNameIsCollapsed()
    {
        foreach (var vector in Vectors("repeatedName").EnumerateArray())
            Assert.Equal(vector.GetProperty("out").GetString(),
                SpeakerPrefix.CollapsingRepeatedName(vector.GetProperty("in").GetString()!));
    }

    /// <summary>Altyazı hattı okumayı çevirmeden önce düzeltir: çevirmene adsız, Latin harfli cümle gider.</summary>
    [Fact]
    public async Task PipelineTranslatesTheCorrectedLine()
    {
        foreach (var vector in Vectors("pipeline").EnumerateArray())
        {
            long clock = 0;
            var frames = Enumerable.Repeat(vector.GetProperty("read").GetString()!, 6).ToArray();
            var translator = new FakeTranslator();
            var pipeline = new SubtitlePipeline(new FakeReader(frames), translator, new FakeSender(), clock: () => clock);
            foreach (var _ in frames)
            {
                await pipeline.ProcessAsync(Frame.Blank(64, 64), new CropRegion());
                await pipeline.WaitForTranslationsAsync();
                clock += 150;
            }
            Assert.Equal([vector.GetProperty("requested").GetString()!], translator.Requested);
        }
    }
}
