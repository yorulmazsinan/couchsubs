// SPDX-License-Identifier: AGPL-3.0-only

using CouchSubs.Core;

namespace CouchSubs.Core.Tests;

[Collection(nameof(SubtitleLog))]
public class FallbackTextReaderTests
{
    private static readonly Frame Image = new(new byte[16 * 16 * 4], 16, 16, 16 * 4);

    /// <summary>Sıradaki sonuç: metin ya da null (hata verir).</summary>
    private sealed class ScriptedReader(params string?[] results) : ITextReader
    {
        private readonly Queue<string?> results = new(results);
        public int Reads { get; private set; }
        public string Read(Frame image) => ReadLines(image, deep: true).Text;
        public Reading ReadLines(Frame image, bool deep)
        {
            Reads++;
            var next = results.Count > 0 ? results.Dequeue() : "";
            return next is null ? throw new InvalidOperationException("device removed") : Reading.FromText(next);
        }
    }

    /// <summary>Uygulamadaki gibi: karar ve sıra ortak.</summary>
    private static FallbackTextReader Make(ITextReader primary, ITextReader? fallback, Action? release = null) =>
        new(primary, fallback, new AdvancedReaderGuard(), new SerialWorker("test"), release, "işlemci");

    [Fact]
    public void Primary_reads_while_it_works()
    {
        var primary = new ScriptedReader("Hello", "There");
        var fallback = new ScriptedReader("windows");
        var reader = Make(primary, fallback);
        Assert.Equal("Hello", reader.ReadLines(Image, deep: false).Text);
        Assert.Equal("There", reader.Read(Image));
        Assert.Equal(0, fallback.Reads);
        Assert.False(reader.FellBack);
    }

    [Fact]
    public void A_failed_frame_is_read_by_the_fallback_and_a_success_resets_the_count()
    {
        var primary = new ScriptedReader(null, null, "ok", null, null, "ok2");
        var fallback = new ScriptedReader("w1", "w2", "w3", "w4");
        var released = 0;
        var reader = Make(primary, fallback, () => released++);
        Assert.Equal("w1", reader.Read(Image));
        Assert.Equal("w2", reader.Read(Image));
        Assert.Equal("ok", reader.Read(Image));
        Assert.Equal("w3", reader.Read(Image));
        Assert.Equal("w4", reader.Read(Image));
        Assert.Equal("ok2", reader.Read(Image));
        Assert.False(reader.FellBack);
        Assert.Equal(0, released);
    }

    [Fact]
    public void Consecutive_failures_release_the_primary_once_and_switch_for_good()
    {
        var primary = new ScriptedReader(null, null, null, "never");
        var fallback = new ScriptedReader("w1", "w2", "w3", "w4", "w5");
        var released = 0;
        var reader = Make(primary, fallback, () => released++);
        for (var i = 1; i <= AdvancedReaderGuard.FailureLimit; i++) Assert.Equal($"w{i}", reader.Read(Image));
        Assert.True(reader.FellBack);
        Assert.Equal(1, released);

        Assert.Equal("w4", reader.Read(Image));
        Assert.Equal("w5", reader.ReadLines(Image, deep: true).Text);
        Assert.Equal(AdvancedReaderGuard.FailureLimit, primary.Reads);
        Assert.Equal(1, released);
    }

    [Fact]
    public void Without_a_fallback_failures_read_nothing_instead_of_throwing()
    {
        var reader = Make(new ScriptedReader(null, null, null), fallback: null);
        for (var i = 0; i < AdvancedReaderGuard.FailureLimit + 1; i++) Assert.Same(Reading.Empty, reader.ReadLines(Image, deep: true));
        Assert.True(reader.FellBack);
    }

    [Fact]
    public void A_failing_release_still_switches_to_the_fallback()
    {
        var reader = Make(new ScriptedReader(null, null, null), new ScriptedReader("a", "b", "c", "d"),
            () => throw new ObjectDisposedException("engine"));
        for (var i = 0; i < AdvancedReaderGuard.FailureLimit; i++) reader.Read(Image);
        Assert.True(reader.FellBack);
        Assert.Equal("d", reader.Read(Image));
    }

    [Fact]
    public void Failures_and_the_switch_are_written_to_the_subtitle_log()
    {
        var folder = Path.Combine(Path.GetTempPath(), "altyazi-log-" + Guid.NewGuid());
        var file = Path.Combine(folder, "altyazi.log");
        try
        {
            SubtitleLog.Enable(file);
            var reader = Make(new ScriptedReader(null, null, null), new ScriptedReader());
            for (var i = 0; i < AdvancedReaderGuard.FailureLimit; i++) reader.Read(Image);
            SubtitleLog.Disable();
            var text = File.ReadAllText(file);
            Assert.Contains("gelişmiş yazı tanıma hata verdi (1/3)", text);
            Assert.Contains("gelişmiş yazı tanıma 3 kez art arda hata verdi, bırakıldı; bu oturumun geri kalanında Windows'un yazı tanıması okuyor", text);
            Assert.Contains("InvalidOperationException: \"device removed\"", text);
        }
        finally
        {
            SubtitleLog.Disable();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Yavaş bilgisayar: okuma elle ilerleyen saatte <c>ms</c> sürer; <c>Hold</c> verilirse okuma orada bekler.</summary>
    private sealed class SlowReader(Action<long> advance, long ms) : ITextReader
    {
        public ManualResetEventSlim? Hold { get; set; }
        public int Reads;
        public string Read(Frame image) => ReadLines(image, deep: true).Text;
        public Reading ReadLines(Frame image, bool deep)
        {
            Interlocked.Increment(ref Reads);
            Hold?.Wait();
            advance(ms);
            return Reading.FromText("advanced");
        }
    }

    private sealed class ConstantReader(string text) : ITextReader
    {
        public string? RecognizerLanguage => "en-US";
        public string Read(Frame image) => text;
    }

    [Fact]
    public void A_frame_does_not_wait_for_a_long_read()
    {
        long now = 0;
        using var hold = new ManualResetEventSlim();
        var guard = new AdvancedReaderGuard(() => Volatile.Read(ref now));
        var worker = new SerialWorker("test", () => Volatile.Read(ref now));
        var primary = new SlowReader(ms => Interlocked.Add(ref now, ms), 3_000) { Hold = hold };
        var released = 0;
        var reader = new FallbackTextReader(primary, new ConstantReader("windows"), guard, worker, () => released++);

        // Süren okuma kareyi en çok SubtitleWaitMs bekletir; eskiden 10 sn'ydi.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("windows", reader.Read(Image));
        Assert.InRange(watch.ElapsedMilliseconds, AdvancedReaderGuard.SubtitleWaitMs - 50, 5_000);

        // Okuma hâlâ sürüyor: sonraki kareler hiç beklemez.
        Interlocked.Add(ref now, AdvancedReaderGuard.SubtitleWaitMs);
        watch.Restart();
        for (var i = 0; i < 5; i++) Assert.Equal("windows", reader.Read(Image));
        Assert.InRange(watch.ElapsedMilliseconds, 0, AdvancedReaderGuard.SubtitleWaitMs - 100);
        Assert.Equal(1, Volatile.Read(ref primary.Reads));
        Assert.False(reader.FellBack);

        // Okuma bitince gelişmiş okumaya dönülür.
        hold.Set();
        Assert.True(SpinWait.SpinUntil(() => worker.RunningMs == 0, 10_000));
        Assert.Equal("advanced", reader.Read(Image));
        Assert.Equal(0, released);
    }

    [Fact]
    public void Sustained_slow_reads_release_the_primary_for_every_reader_and_every_rebuilt_pipeline()
    {
        long now = 0;
        var guard = new AdvancedReaderGuard(() => Volatile.Read(ref now));
        var worker = new SerialWorker("test", () => 0);
        var primary = new SlowReader(ms => Interlocked.Add(ref now, ms), 2_700);
        var released = 0;
        FallbackTextReader Pipeline() => new(primary, new ConstantReader("windows"), guard, worker, () => released++);

        var subtitles = Pipeline();
        var areas = Pipeline();
        var reads = 0;
        while (!subtitles.FellBack && reads < 20)
        {
            Assert.Equal("advanced", subtitles.Read(Image));
            // Hat arada yeniden kuruldu (takılma, dil değişimi): sayım sıfırlanmaz.
            if (++reads == 4) subtitles = Pipeline();
        }
        Assert.Equal(AdvancedReaderGuard.WarmUpReads + 4, reads);
        Assert.Equal(1, released);
        Assert.True(areas.FellBack);
        Assert.Equal("windows", areas.ReadScreen(Image).Text);
        Assert.Equal("windows", Pipeline().Read(Image));
        Assert.Equal(reads, primary.Reads);
    }

    [Fact]
    public void A_slow_primary_keeps_reading_when_there_is_nothing_to_fall_back_to()
    {
        long now = 0;
        var guard = new AdvancedReaderGuard(() => Volatile.Read(ref now));
        var released = 0;
        var reader = new FallbackTextReader(new SlowReader(ms => Interlocked.Add(ref now, ms), 2_700), null, guard,
                                            new SerialWorker("test", () => 0), () => released++);
        for (var i = 0; i < 10; i++) Assert.Equal("advanced", reader.Read(Image));
        Assert.True(guard.IsSlow);
        Assert.False(reader.FellBack);
        Assert.Equal(0, released);
    }

    [Fact]
    public void A_session_closed_by_someone_else_is_not_a_failure()
    {
        var guard = new AdvancedReaderGuard();
        var worker = new SerialWorker("test");
        var reader = new FallbackTextReader(new ConstantReader("advanced"), new ConstantReader("windows"), guard, worker);
        Assert.Equal("advanced", reader.Read(Image));
        worker.Close(() => { });
        for (var i = 0; i < 5; i++) Assert.Equal("windows", reader.Read(Image));
        Assert.Equal(AdvancedReaderGuard.State.Trusted, guard.Current);
    }

    [Fact]
    public void The_slow_decision_is_written_to_the_subtitle_log()
    {
        var folder = Path.Combine(Path.GetTempPath(), "altyazi-log-" + Guid.NewGuid());
        var file = Path.Combine(folder, "altyazi.log");
        try
        {
            SubtitleLog.Enable(file);
            long now = 0;
            var guard = new AdvancedReaderGuard(() => Volatile.Read(ref now));
            var reader = new FallbackTextReader(new SlowReader(ms => Interlocked.Add(ref now, ms), 2_700), new ConstantReader("windows"),
                                                guard, new SerialWorker("test", () => 0), device: "işlemci");
            for (var i = 0; i < 10; i++) reader.Read(Image);
            SubtitleLog.Disable();
            Assert.Contains("gelişmiş yazı tanıma (işlemci) yavaş kaldı: son 4 okumanın ortancası 2700 ms (sınır 1000 ms), 6 okuma, 0 kare yetişmedi; "
                            + "Windows'un yazı tanıması okuyor (dil: en-US), uygulama kapanana ya da ayarda yeniden seçilene kadar", File.ReadAllText(file));
        }
        finally
        {
            SubtitleLog.Disable();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    // --- Ekran kartı (#1966) ---

    private static readonly GraphicsCard Card = new("10de:28e0", "NVIDIA GeForce RTX 4060 Laptop GPU", "32.0.15.9186");

    /// <summary>Ekran kartındaki okuma: elle ilerleyen saatte <c>ms</c> sürer, sonra verilen hatayı verir.</summary>
    private sealed class CardReader(Action<long> advance, long ms, string? error) : ITextReader
    {
        public ManualResetEventSlim? Hold { get; set; }
        public int Reads;
        public string Read(Frame image)
        {
            Interlocked.Increment(ref Reads);
            Hold?.Wait();
            advance(ms);
            return error is null ? "card" : throw new InvalidOperationException(error);
        }
    }

    private const string Removed = "CommandQueue.cpp(29)\\onnxruntime.DLL!00007FF8A21C0D02: (caller: 00007FF8A21C0D02) Exception(1) tid(5a4) 887A0005 GPU";

    /// Kart ilk hatada bırakılır, oturum kapanır, sonra hat yeniden kurulur; işlemcideki okuyucu baştan sayılır.
    [Fact]
    public void A_lost_card_is_left_at_the_first_error_and_the_reader_reopens_on_the_processor()
    {
        long now = 0;
        var guard = new AdvancedReaderGuard(() => Volatile.Read(ref now), new GraphicsCardGuard(null, () => Volatile.Read(ref now), () => 0));
        var worker = new SerialWorker("test", () => 0);
        var steps = new List<string>();
        var primary = new CardReader(ms => Interlocked.Add(ref now, ms), 90, Removed);
        var reader = new FallbackTextReader(primary, new ConstantReader("windows"), guard, worker,
            () => { steps.Add("release"); worker.Close(() => { }); }, "ekran kartı", Card);
        guard.Changed += () => steps.Add(reader.Reopens ? "reopen" : "changed");

        Assert.Equal("windows", reader.Read(Image));
        Assert.Equal(["release", "reopen"], steps);
        Assert.False(reader.FellBack);
        // Hat yeniden kurulana kadar Windows'unki okur; kartta bir okuma daha yapılmaz.
        Assert.Equal("windows", reader.Read(Image));
        Assert.Equal(1, primary.Reads);
        Assert.False(guard.Cards.Allows(Card, out _));

        // İşlemcideki okuyucu: gelişmiş okuma sürer, yavaşsa eskisi gibi bırakılır.
        Assert.True(guard.Opens(hasFallback: true));
        var cpu = new FallbackTextReader(new SlowReader(ms => Interlocked.Add(ref now, ms), 2_700), new ConstantReader("windows"), guard,
                                         new SerialWorker("test", () => 0), device: "işlemci");
        for (var i = 0; i < AdvancedReaderGuard.WarmUpReads + 4; i++) Assert.Equal("advanced", cpu.Read(Image));
        Assert.True(guard.IsSlow);
        Assert.Equal("windows", cpu.Read(Image));
    }

    /// CS-YGY2SZ: okuma 10 sn'yi bulunca karar beklemeden verilir; arkada gelen hata yeni okuyucuya sayılmaz.
    [Fact]
    public void A_hung_card_is_left_while_the_read_is_still_running()
    {
        long now = 0;
        using var hold = new ManualResetEventSlim();
        var guard = new AdvancedReaderGuard(() => Volatile.Read(ref now), new GraphicsCardGuard(null, () => Volatile.Read(ref now), () => 0));
        var worker = new SerialWorker("test", () => Volatile.Read(ref now));
        var lost = 0;
        guard.Cards.Lost += () => Interlocked.Increment(ref lost);
        var changes = 0;
        guard.Changed += () => changes++;
        var closed = new ManualResetEventSlim();
        var primary = new CardReader(ms => Interlocked.Add(ref now, ms), 5_000, "Unspecified error") { Hold = hold };
        var reader = new FallbackTextReader(primary, new ConstantReader("windows"), guard, worker, () => worker.Close(closed.Set), "ekran kartı", Card);

        Assert.Equal("windows", reader.Read(Image));
        Assert.False(guard.Cards.Left);
        Interlocked.Add(ref now, AdvancedReaderGuard.EndlessReadMs);
        Assert.Equal("windows", reader.Read(Image));
        Assert.True(guard.Cards.Left);
        Assert.True(reader.Reopens);
        Assert.Equal(1, changes);
        // Oturum, süren okuma bitmeden bırakılmaz.
        Assert.False(closed.IsSet);
        for (var i = 0; i < 3; i++) Assert.Equal("windows", reader.Read(Image));
        Assert.Equal(0, Volatile.Read(ref lost));

        hold.Set();
        Assert.True(closed.Wait(10_000));
        // Kodsuz hata, ama 10 sn'den uzun okumanın sonunda: kart sıfırlandı sayılır, pencere haberdar olur.
        Assert.Equal(1, Volatile.Read(ref lost));
        Assert.Equal(1, changes);
        Assert.Equal(AdvancedReaderGuard.State.Trusted, guard.Current);
    }

    /// Windows'un dil paketi yok: yavaş kart okumayı sürdürür, sıfırlanınca işlemcide yeniden açılır (okuyucusuz kalınmaz).
    [Fact]
    public void A_slow_card_that_is_lost_without_a_fallback_still_reopens_on_the_processor()
    {
        long now = 0;
        var guard = new AdvancedReaderGuard(() => Volatile.Read(ref now), new GraphicsCardGuard(null, () => Volatile.Read(ref now), () => 0));
        var worker = new SerialWorker("test", () => 0);
        FallbackTextReader On(ITextReader primary) => new(primary, null, guard, worker, () => worker.Close(() => { }), "ekran kartı", Card);
        var slow = On(new SlowReader(ms => Interlocked.Add(ref now, ms), 2_700));
        for (var i = 0; i < 8; i++) Assert.Equal("advanced", slow.Read(Image));
        Assert.True(guard.IsSlow);
        Assert.False(slow.Reopens);
        Assert.Equal("", On(new CardReader(ms => Interlocked.Add(ref now, ms), 90, Removed)).Read(Image));
        Assert.True(slow.Reopens);
    }

    /// Sağlam kart: kısa hatalar, takılmalar ve olağan okumalar eskisi gibi; kart hiç bırakılmaz.
    [Fact]
    public void A_healthy_card_is_read_exactly_as_before()
    {
        long now = 0;
        var guard = new AdvancedReaderGuard(() => Volatile.Read(ref now), new GraphicsCardGuard(null, () => Volatile.Read(ref now), () => 0));
        var random = new Random(1966);
        var primary = new CardReader(_ => Interlocked.Add(ref now, random.Next(45, 500)), 0, null);
        var released = 0;
        var reader = new FallbackTextReader(primary, new ConstantReader("windows"), guard, new SerialWorker("test", () => 0), () => released++, "ekran kartı", Card);
        for (var i = 0; i < 2_000; i++) Assert.Equal("card", reader.Read(Image));
        Interlocked.Add(ref now, 9_000);
        Assert.Equal("card", reader.Read(Image));

        var failing = new FallbackTextReader(new ScriptedReader(null, null, "ok"), new ConstantReader("windows"), guard,
                                             new SerialWorker("test", () => 0), () => released++, "ekran kartı", Card);
        Assert.Equal(["windows", "windows", "ok"], Enumerable.Range(0, 3).Select(_ => failing.Read(Image)));
        Assert.False(guard.Cards.Left);
        Assert.False(reader.Reopens);
        Assert.Equal(0, released);
        Assert.Equal(AdvancedReaderGuard.State.Trusted, guard.Current);
    }

    /// İşlemcide kart kuralı işlemez: çok uzun okuma eskisi gibi "yavaş" sayılır.
    [Fact]
    public void On_the_processor_an_endless_read_still_means_slow()
    {
        long now = 0;
        var guard = new AdvancedReaderGuard(() => Volatile.Read(ref now));
        var reader = new FallbackTextReader(new SlowReader(ms => Interlocked.Add(ref now, ms), 12_000), new ConstantReader("windows"), guard,
                                            new SerialWorker("test", () => 0), device: "işlemci");
        reader.Read(Image);
        Assert.True(guard.IsSlow);
        Assert.False(guard.Cards.Left);
    }
}
