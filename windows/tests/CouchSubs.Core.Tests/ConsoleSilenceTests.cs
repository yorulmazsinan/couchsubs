// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using Xunit;

namespace CouchSubs.Core.Tests;

/// <summary>
/// PS5'in oturum ortasında tamamen susması ve ağa duyuru (#1862). Ortak deneme dosyası console-silence.json (Mac/iPhone
/// <c>ConsoleSilenceTests</c>, Android <c>ConsoleSilenceTest</c> aynı dosyayı okur).
/// </summary>
public sealed class ConsoleSilenceTests
{
    private static readonly JsonElement Fixture = JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("console-silence.json"))).RootElement;

    private static List<JsonElement> Cases(string group)
    {
        var cases = Fixture.GetProperty(group).EnumerateArray().ToList();
        Assert.NotEmpty(cases);
        return cases;
    }

    private static long? Number(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetInt64();

    private static List<string> Strings(JsonElement value) => value.EnumerateArray().Select(item => item.GetString()!).ToList();

    [Fact]
    public void SilenceCases()
    {
        foreach (var item in Cases("silence"))
        {
            var silence = new ConsoleSilence();
            foreach (var (index, step) in item.GetProperty("steps").EnumerateArray().Index())
            {
                var label = $"{item.GetProperty("name").GetString()} #{index}";
                if (step.TryGetProperty("connected", out var connected))
                {
                    silence.Connected(connected.GetInt64());
                    continue;
                }
                if (step.TryGetProperty("ended", out var ended))
                {
                    var closing = silence.Ended(ended.GetInt64());
                    Assert.True(closing == step.GetProperty("line").GetString(), $"{label}: {closing}");
                    continue;
                }
                var notice = step.GetProperty("notice").GetString();
                var asked = 0;
                var lines = silence.Tick(step.GetProperty("at").GetInt64(),
                    new(Number(step.GetProperty("received")), Number(step.GetProperty("heartbeat")), Number(step.GetProperty("picture"))),
                    () =>
                    {
                        asked++;
                        return notice == "ok" ? null : notice;
                    });
                Assert.True(Strings(step.GetProperty("lines")).SequenceEqual(lines), $"{label}: {string.Join(" | ", lines)}");
                Assert.True(asked == (notice is null ? 0 : 1), $"{label}: {asked} duyuru");
                Assert.True(silence.NextPollMs == step.GetProperty("poll").GetInt32(), $"{label}: {silence.NextPollMs} ms");
            }
        }
    }

    [Fact]
    public void AddressCases()
    {
        foreach (var item in Cases("addresses"))
        {
            var label = item.GetProperty("name").GetString();
            var choice = NetworkNotice.Select(item.GetProperty("local").GetString()!, item.GetProperty("prefix").GetInt32(),
                item.TryGetProperty("pointToPoint", out var direct) && direct.GetBoolean(), item.GetProperty("console").GetString()!,
                item.TryGetProperty("avoid", out var avoid) ? Strings(avoid) : [], item.GetProperty("round").GetInt32());
            var expected = item.GetProperty("expect");
            if (expected.ValueKind == JsonValueKind.String)
                Assert.True(expected.GetString() == choice.Refusal && choice.Targets.Count == 0, $"{label}: {choice.Refusal}");
            else
                Assert.True(choice.Refusal is null && Strings(expected).SequenceEqual(choice.Targets), $"{label}: {string.Join(", ", choice.Targets)}");
        }
    }

    /// <summary>Duyurular bekçinin 15 sn'sinden önce biter, düzenli aralık konsolun 20 dakikasının çok altındadır.</summary>
    [Fact]
    public void Timings()
    {
        Assert.True(ConsoleSilence.RecoverySteps[^1] < 15_000);
        Assert.Equal(ConsoleSilence.SilentMs, ConsoleSilence.RecoverySteps[0]);
        Assert.True(ConsoleSilence.NoticeEveryMs * 4 <= 1_200_000);
    }
}
