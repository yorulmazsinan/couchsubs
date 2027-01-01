// SPDX-License-Identifier: AGPL-3.0-only

using CouchSubs.Core.Dubbing;
using Xunit;

namespace CouchSubs.Core.Tests;

/// <summary>Mac RecentSpeechTests.swift ile aynı durumlar.</summary>
public class RecentSpeechTests
{
    private static SpeechAudio Clip(int count = 2) => new(Enumerable.Repeat(0.1f, count).ToArray(), 24000);

    [Fact]
    public async Task ReplayUsesSameClipOnlyForMatchingVoiceAndPreparedText()
    {
        var cache = new RecentSpeech();
        var calls = 0;
        var text = SpeechText.Prepare("Buradayım.", null);
        foreach (var (voice, phrase) in new[]
                 {
                     (DubbingVoice.Male1, text), (DubbingVoice.Male1, text), (DubbingVoice.Female1, text),
                     (DubbingVoice.Male1, "[mutlu] " + text),
                 })
            await cache.AudioAsync(voice, phrase, () => { calls++; return Task.FromResult(Clip()); });
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task LeastRecentlyUsedClipIsEvictedAndLargeClipDoesNotFlushCache()
    {
        var cache = new RecentSpeech(sampleLimit: 4);
        List<string> misses = [];
        foreach (var text in new[] { "A", "B", "A", "C", "long", "A", "B", "long" })
            await cache.AudioAsync(DubbingVoice.Male2, text, () =>
            {
                misses.Add(text);
                return Task.FromResult(Clip(text == "long" ? 5 : 2));
            });
        Assert.Equal(["A", "B", "C", "long", "B", "long"], misses);
    }

    [Fact]
    public async Task FailedAndEmptyResultsCanBeRetried()
    {
        var cache = new RecentSpeech();
        await Assert.ThrowsAsync<IOException>(() =>
            cache.AudioAsync(DubbingVoice.Female2, "Merhaba", () => Task.FromException<SpeechAudio>(new IOException())));
        Assert.Empty((await cache.AudioAsync(DubbingVoice.Female2, "Merhaba", () => Task.FromResult(Clip(0)))).Samples);
        Assert.Equal(2, (await cache.AudioAsync(DubbingVoice.Female2, "Merhaba", () => Task.FromResult(Clip()))).Samples.Length);
    }

    [Fact]
    public async Task ShortClipsAlsoHaveAnEntryLimit()
    {
        var cache = new RecentSpeech();
        var calls = 0;
        foreach (var n in Enumerable.Range(0, RecentSpeech.ClipLimit + 1).Append(RecentSpeech.ClipLimit).Append(0))
            await cache.AudioAsync(DubbingVoice.Female3, n.ToString(), () => { calls++; return Task.FromResult(Clip()); });
        Assert.Equal(RecentSpeech.ClipLimit + 2, calls);
    }
}
