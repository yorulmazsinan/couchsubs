// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using CouchSubs.Core.Dubbing;

namespace CouchSubs.Core.Tests;

/// <summary>"Hızlı" seslendirme: cihazın hangi sesi hangi tonla konuşur. Ortak deneme dosyası
/// core/Tests/CouchSubsCoreTests/Fixtures/system-voices.json (Mac SystemVoicesTests.swift ve Android SystemVoicesTest.kt aynı
/// dosyayı okur).</summary>
public class SystemVoicesTests
{
    private static VoiceGender? GenderOf(JsonElement value) => value.GetString() switch
    {
        "female" => VoiceGender.Female,
        "male" => VoiceGender.Male,
        _ => null,
    };

    [Fact]
    public void SharedVectors()
    {
        using var vectors = JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("system-voices.json")));
        var cases = vectors.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        Assert.True(cases.Length > 5);
        foreach (var item in cases)
        {
            var name = item.GetProperty("name").GetString()!;
            SystemVoice[] voices = [.. item.GetProperty("voices").EnumerateArray().Select(voice => new SystemVoice(
                voice.GetProperty("id").GetString()!, GenderOf(voice.GetProperty("gender")),
                voice.TryGetProperty("hertz", out var hertz) ? hertz.GetDouble() : null))];
            Assert.True(GenderOf(item.GetProperty("missing")) == SystemVoices.MissingGender(voices), name);
            var picks = item.GetProperty("picks").EnumerateArray().ToArray();
            Assert.Equal(DubbingVoices.All.Select(voice => voice.FileName()), picks.Select(pick => pick.GetProperty("voice").GetString()));
            foreach (var pick in picks)
            {
                var voice = pick.GetProperty("voice").GetString()!;
                var expected = new SystemVoiceChoice(pick.GetProperty("id").GetString(), pick.GetProperty("pitch").GetDouble(), pick.GetProperty("rate").GetDouble());
                Assert.True(expected == SystemVoices.Choose(DubbingVoices.Named(voice), voices), $"{name}: {voice}");
            }
        }
    }

    /// <summary>Ses türü motora adresin adıyla gider ("…/voices/female_2.wav").</summary>
    [Fact]
    public void VoiceIsFoundByItsFileName()
    {
        foreach (var voice in DubbingVoices.All) Assert.Equal(voice, DubbingVoices.Named(voice.FileName()));
        Assert.Equal(DubbingVoice.Male1, DubbingVoices.Named("bilinmeyen"));
    }
}
