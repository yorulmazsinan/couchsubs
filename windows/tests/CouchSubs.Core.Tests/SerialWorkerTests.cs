// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using CouchSubs.Core;

namespace CouchSubs.Core.Tests;

public class SerialWorkerTests
{
    private const int Patience = 10_000;

    [Fact]
    public void Runs_the_work_and_hands_over_its_result_or_error()
    {
        var worker = new SerialWorker("test");
        Assert.True(worker.TryRun(() => 42, Patience, out var result));
        Assert.Equal(42, result);
        Assert.Throws<InvalidOperationException>(() => worker.TryRun<int>(() => throw new InvalidOperationException(), Patience, out _));
        Assert.True(worker.TryRun(() => "sonra", Patience, out var next));
        Assert.Equal("sonra", next);
        Assert.Equal(0, worker.RunningMs);
        worker.Close(() => { });
    }

    [Fact]
    public void Callers_from_several_threads_never_overlap()
    {
        var worker = new SerialWorker("test");
        int inside = 0, overlaps = 0, done = 0;
        Parallel.For(0, 40, _ =>
        {
            Assert.True(worker.TryRun(() =>
            {
                if (Interlocked.Increment(ref inside) != 1) Interlocked.Increment(ref overlaps);
                Thread.SpinWait(2_000);
                Interlocked.Decrement(ref inside);
                return Interlocked.Increment(ref done);
            }, Patience, out int _));
        });
        Assert.Equal(0, overlaps);
        Assert.Equal(40, done);
        worker.Close(() => { });
    }

    [Fact]
    public void A_caller_leaves_a_long_run_and_the_next_one_does_not_wait_at_all()
    {
        long now = 0;
        var worker = new SerialWorker("test", () => Volatile.Read(ref now));
        using var gate = new ManualResetEventSlim();
        using var ended = new ManualResetEventSlim();
        Assert.False(worker.TryRun(() => { gate.Wait(); ended.Set(); return 1; }, waitMs: 1_000, out _));

        // Süren iş beklenen süreyi geçti: sonraki çağıran hiç beklemez, işi de sıraya girmez.
        Volatile.Write(ref now, 5_000);
        Assert.Equal(5_000, worker.RunningMs);
        var ran = false;
        var watch = Stopwatch.StartNew();
        Assert.False(worker.TryRun(() => ran = true, waitMs: 5_000, out _));
        Assert.InRange(watch.ElapsedMilliseconds, 0, 2_000);

        // Daha uzun beklemeye razı olan sıraya girer; süresi dolunca işi hiç çalışmaz.
        Assert.False(worker.TryRun(() => ran = true, waitMs: 5_100, out _));
        gate.Set();
        Assert.True(ended.Wait(Patience));
        Assert.True(worker.TryRun(() => 7, Patience, out _));
        Assert.False(ran);
        worker.Close(() => { });
    }

    [Fact]
    public async Task Closing_never_waits_for_the_running_work()
    {
        var worker = new SerialWorker("test");
        using var gate = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        using var released = new ManualResetEventSlim();
        var order = new List<string>();
        var reading = Task.Run(() => worker.TryRun(() => { started.Set(); gate.Wait(); order.Add("okuma"); return 1; }, Patience, out _));
        Assert.True(started.Wait(Patience));
        var waiting = Task.Run(() => worker.TryRun(() => 2, Patience, out _));

        var watch = Stopwatch.StartNew();
        worker.Close(() => { order.Add("bırakma"); released.Set(); });
        worker.Close(() => order.Add("ikinci"));
        Assert.InRange(watch.ElapsedMilliseconds, 0, 2_000);
        Assert.False(released.IsSet);
        // Sıradaki iş beklemeden düşer, yeni iş alınmaz.
        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
        Assert.Throws<ObjectDisposedException>(() => worker.TryRun(() => 3, Patience, out _));

        gate.Set();
        Assert.True(released.Wait(Patience));
        Assert.True(await reading);
        Assert.Equal(["okuma", "bırakma"], order);
    }

    [Fact]
    public void Closing_an_unused_or_failing_worker_is_harmless()
    {
        using var released = new ManualResetEventSlim();
        new SerialWorker("test").Close(() => { released.Set(); throw new InvalidOperationException(); });
        Assert.True(released.Wait(Patience));
    }

    [Fact]
    public void The_awake_clock_moves_forward()
    {
        var before = AwakeClock.Now();
        Thread.Sleep(60);
        Assert.InRange(AwakeClock.Now() - before, 20, 10_000);
    }
}
