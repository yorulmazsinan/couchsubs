// SPDX-License-Identifier: AGPL-3.0-only

using CouchSubs.Core;

namespace CouchSubs.Core.Tests;

/// <summary>Gelişmiş yazı tanımanın bırakılma kararı (#1958).</summary>
public class AdvancedReaderGuardTests
{
    /// <summary>Elle ilerleyen saatle okuma dizisi: her okuma saati kendi süresi kadar ilerletir, arada <c>idle</c> geçer.</summary>
    private sealed class Bench
    {
        public long Now;
        public AdvancedReaderGuard Guard { get; }
        public Bench() => Guard = new AdvancedReaderGuard(() => Now);

        public string? Read(long ms, bool subtitle = true, long idle = 30)
        {
            Now += ms;
            var reason = Guard.Completed(ms, subtitle);
            Now += idle;
            return reason;
        }
    }

    [Fact]
    public void Normal_speed_is_kept_even_while_the_graphics_card_is_shared()
    {
        var bench = new Bench();
        var random = new Random(1958);
        // 10 dakika: 45–115 ms; her dakikanın yarısında ekran kartı paylaşılıyor (200–500 ms), arada tek tük 1,5–4 sn'lik takılma.
        for (var i = 0; bench.Now < 600_000; i++)
        {
            var shared = bench.Now / 30_000 % 2 == 1;
            var ms = i % 40 == 39 ? random.Next(1_500, 4_000) : shared ? random.Next(200, 500) : random.Next(45, 115);
            Assert.Null(bench.Read(ms));
        }
        Assert.Equal(AdvancedReaderGuard.State.Trusted, bench.Guard.Current);
    }

    [Fact]
    public void Slow_first_reads_are_the_model_warming_up()
    {
        var bench = new Bench();
        for (var i = 0; i < AdvancedReaderGuard.WarmUpReads; i++) Assert.Null(bench.Read(6_000));
        for (var i = 0; i < 50; i++) Assert.Null(bench.Read(90));
        Assert.False(bench.Guard.IsSlow);
    }

    [Fact]
    public void A_short_overload_does_not_decide()
    {
        var bench = new Bench();
        for (var i = 0; i < 10; i++) bench.Read(90);
        // Yükleme ekranı: 8 sn boyunca her okuma 1,2–2 sn.
        foreach (var ms in new long[] { 1_200, 2_000, 1_500, 1_800, 1_300 }) Assert.Null(bench.Read(ms));
        for (var i = 0; i < 10; i++) Assert.Null(bench.Read(90));
        // Süre baştan sayılır: ikinci kısa yük birincinin üstüne eklenmez.
        foreach (var ms in new long[] { 1_200, 2_000, 1_500, 1_800, 1_300 }) Assert.Null(bench.Read(ms));
        Assert.False(bench.Guard.IsSlow);
    }

    [Fact]
    public void The_reported_computer_is_found_slow_within_half_a_minute()
    {
        var bench = new Bench();
        var changes = 0;
        bench.Guard.Changed += () => changes++;
        string? reason = null;
        foreach (var ms in new long[] { 4_500, 2_766, 2_356, 2_650, 2_765, 2_713, 3_078, 2_900 })
            if ((reason = bench.Read(ms)) is not null) break;
        Assert.NotNull(reason);
        Assert.InRange(bench.Now, 0, 30_000);
        Assert.Contains("ortancası 2713 ms (sınır 1000 ms)", reason);
        Assert.True(bench.Guard.IsSlow);
        Assert.Equal(1, changes);
        // Karardan sonra biten okumalar yeniden karar üretmez.
        Assert.Null(bench.Read(20_000));
        Assert.Null(bench.Guard.Late(20_000, out _));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Reads_just_over_the_limit_decide_only_after_the_sustained_time()
    {
        var bench = new Bench();
        for (var i = 0; i < 5; i++) bench.Read(90);
        var started = bench.Now;
        while (bench.Read(1_150) is null) Assert.InRange(bench.Now - started, 0, 15_000);
        Assert.InRange(bench.Now - started, AdvancedReaderGuard.SustainedMs, 15_000);
    }

    [Fact]
    public void One_endless_read_is_enough_even_while_warming_up()
    {
        var finished = new Bench();
        Assert.Contains("tek okuma 17000 ms sürdü", finished.Read(17_000));
        Assert.True(finished.Guard.IsSlow);

        var running = new Bench();
        Assert.Null(running.Guard.Late(1_000, out var first));
        Assert.True(first);
        Assert.Null(running.Guard.Late(9_900, out first));
        Assert.False(first);
        Assert.Contains("süren okuma 10000 ms'dir bitmedi", running.Guard.Late(10_000, out _));
        Assert.True(running.Guard.IsSlow);
    }

    [Fact]
    public void Large_areas_do_not_count_as_slow_subtitle_reads()
    {
        var bench = new Bench();
        for (var i = 0; i < 40; i++) Assert.Null(bench.Read(2_500, subtitle: false));
        Assert.False(bench.Guard.IsSlow);
    }

    [Fact]
    public void Slow_is_remembered_for_new_sessions_until_the_reader_is_chosen_again()
    {
        var bench = new Bench();
        bench.Read(12_000);
        bench.Guard.NewSession();
        Assert.True(bench.Guard.IsSlow);
        Assert.False(bench.Guard.Opens(hasFallback: true));
        // Dönülecek okuyucu yoksa yavaş da olsa gelişmiş açılır.
        Assert.True(bench.Guard.Opens(hasFallback: false));
        Assert.True(bench.Guard.IsSlow);
        bench.Guard.Forget();
        Assert.Equal(AdvancedReaderGuard.State.Trusted, bench.Guard.Current);
        Assert.True(bench.Guard.Opens(hasFallback: true));
    }

    [Fact]
    public void Failing_lasts_for_the_session_only()
    {
        var bench = new Bench();
        for (var i = 1; i <= AdvancedReaderGuard.FailureLimit; i++) Assert.Equal(i, bench.Guard.Failed());
        Assert.Equal(AdvancedReaderGuard.State.Failing, bench.Guard.Current);
        Assert.Null(bench.Guard.Failed());
        Assert.False(bench.Guard.Opens(hasFallback: true));
        bench.Guard.NewSession();
        Assert.True(bench.Guard.Opens(hasFallback: true));
        Assert.Equal(1, bench.Guard.Failed());
    }
}
