// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using Xunit;

namespace CouchSubs.Core.Tests;

/// <summary>PS5 "already in use" yeniden denemesinde durum metni (#1920). Ortak deneme dosyası inuse-retry.json (Mac/iPhone
/// <c>InUseRetryTests</c>, Android <c>InUseRetryTest</c> aynı dosyayı okur).</summary>
public sealed class InUseRetryTests
{
    private static InUseRetry.Event Parse(string name) => name switch
    {
        "connecting" => InUseRetry.Event.Connecting,
        "streaming" => InUseRetry.Event.Streaming,
        "inUse" => InUseRetry.Event.InUse,
        _ => InUseRetry.Event.OtherDisconnect,
    };

    [Fact]
    public void FixtureCases()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(PackFixtures.Path("inuse-retry.json")));
        Assert.Equal(InUseRetry.ReleasingTries, fixture.RootElement.GetProperty("releasingTries").GetInt32());
        var cases = fixture.RootElement.GetProperty("cases").EnumerateArray().ToList();
        Assert.NotEmpty(cases);
        foreach (var item in cases)
        {
            var name = item.GetProperty("name").GetString();
            var events = item.GetProperty("events").EnumerateArray().Select(e => e.GetString()!).ToList();
            var releasing = item.GetProperty("releasing").EnumerateArray().Select(e => e.GetBoolean()).ToList();
            Assert.Equal(events.Count, releasing.Count);
            var retry = new InUseRetry();
            for (var index = 0; index < events.Count; index++)
            {
                retry.Note(Parse(events[index]));
                Assert.True(releasing[index] == retry.Releasing, $"{name} #{index} {events[index]}");
            }
        }
    }

    [Fact]
    public void ResetForgetsTheCount()
    {
        var retry = new InUseRetry();
        for (var i = 0; i < 5; i++) retry.Note(InUseRetry.Event.InUse);
        Assert.False(retry.Releasing);
        retry.Reset();
        retry.Note(InUseRetry.Event.InUse);
        Assert.True(retry.Releasing);
    }
}
