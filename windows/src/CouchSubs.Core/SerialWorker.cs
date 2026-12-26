// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace CouchSubs.Core;

/// <summary>
/// İşleri tek bir arka plan iş parçacığında sırayla çalıştırır; çağıran en çok verdiği süre kadar bekler. Gelişmiş yazı
/// tanımanın oturumu (DirectML) aynı anda tek okuma yapar. Eskiden okuyucular oturumu kilitliyordu ve zayıf bilgisayarda
/// birkaç saniyelik bir okuma, kilidi bekleyen kareyi 10 sn'ye, oturumu kapatmak isteyen arayüzü okuma bitene kadar
/// durduruyordu (#1958). Burada süresi dolan çağıran beklemeyi bırakır (iş başladıysa arkada biter, sonucu atılır; sırası
/// gelmediyse hiç çalışmaz), <see cref="Close"/> ise hiç beklemez.
/// </summary>
/// <param name="clock">Milisaniye saati; verilmezse uykuda geçen süreyi saymayan <see cref="AwakeClock"/>.</param>
public sealed class SerialWorker(string name, Func<long>? clock = null)
{
    private sealed class Job(Action run)
    {
        public Action Run { get; } = run;
        public bool Started, Finished, Abandoned;
    }

    private readonly Func<long> now = clock ?? AwakeClock.Now;
    private readonly object gate = new();
    private readonly Queue<Job> jobs = new();
    private Thread? thread;
    private long? runningSince;
    private bool closed;
    private Action? release;

    /// <summary>Süren işin ne kadardır sürdüğü (ms); iş yoksa 0.</summary>
    public long RunningMs
    {
        get { lock (gate) return Running(); }
    }

    /// <summary><see cref="Close"/> çağrıldı; yeni iş alınmaz.</summary>
    public bool IsClosed
    {
        get { lock (gate) return closed; }
    }

    /// <summary>
    /// İşi sıraya koyar ve en çok <paramref name="waitMs"/> bekler. Süren iş zaten bu kadardır bitmediyse hiç beklenmez:
    /// takılan bir okuma her kareyi ayrıca bekletmesin.
    /// </summary>
    /// <returns>İş süresinde bittiyse true. İşin verdiği hata çağırana aynen verilir.</returns>
    /// <exception cref="ObjectDisposedException">Kapatıldı.</exception>
    public bool TryRun<T>(Func<T> work, int waitMs, out T? result)
    {
        T? value = default;
        ExceptionDispatchInfo? failure = null;
        var job = new Job(() =>
        {
            try { value = work(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        });
        result = default;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (Running() >= waitMs) return false;
            jobs.Enqueue(job);
            EnsureThread();
            Monitor.PulseAll(gate);
            var started = System.Diagnostics.Stopwatch.StartNew();
            while (!job.Finished)
            {
                ObjectDisposedException.ThrowIf(closed && !job.Started, this);
                var left = waitMs - started.ElapsedMilliseconds;
                if (left <= 0)
                {
                    job.Abandoned = true;
                    return false;
                }
                Monitor.Wait(gate, (int)left);
            }
        }
        failure?.Throw();
        result = value;
        return true;
    }

    /// <summary>
    /// Yeni iş alınmaz, sıradakiler düşer; <paramref name="release"/> süren iş bitince aynı iş parçacığında çalışır. Çağıranı
    /// hiç bekletmez (arayüzden de çağrılır). İkinci çağrı bir şey yapmaz.
    /// </summary>
    public void Close(Action release)
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            this.release = release;
            jobs.Clear();
            EnsureThread();
            Monitor.PulseAll(gate);
        }
    }

    // gate altında.
    private long Running() => runningSince is { } since ? Math.Max(0, now() - since) : 0;

    // gate altında. İlk işte kurulur; uygulama kapanırken süreci tutmaz.
    private void EnsureThread()
    {
        if (thread is not null) return;
        thread = new Thread(Work) { IsBackground = true, Name = name };
        thread.Start();
    }

    private void Work()
    {
        while (true)
        {
            Job job;
            lock (gate)
            {
                while (jobs.Count == 0 && !closed) Monitor.Wait(gate);
                if (closed) break;
                job = jobs.Dequeue();
                if (job.Abandoned) continue;
                job.Started = true;
                runningSince = now();
            }
            job.Run();
            lock (gate)
            {
                runningSince = null;
                job.Finished = true;
                Monitor.PulseAll(gate);
            }
        }
        try
        {
            release?.Invoke();
        }
        catch (Exception error)
        {
            // Arka plan iş parçacığından kaçan hata süreci kapatırdı.
            SubtitleLog.Write($"{name} bırakılırken hata: {error.GetType().Name}");
        }
    }
}

/// <summary>
/// Bilgisayar uyanıkken geçen süre (ms). <see cref="Environment.TickCount64"/> Windows'ta uykuyu da sayar: okuma sürerken
/// uyuyan bilgisayarda o okuma saatlerce sürmüş görünür ve gelişmiş yazı tanıma yanlışlıkla "yavaş" sayılırdı.
/// </summary>
public static class AwakeClock
{
    public static long Now() =>
        OperatingSystem.IsWindows() && QueryUnbiasedInterruptTime(out var ticks) ? (long)(ticks / 10_000) : Environment.TickCount64;

    /// <summary>Bilgisayarın açılışından beri uykuda geçen süre (ms); artışı arada uyunduğunu gösterir. Windows dışında 0.</summary>
    public static long Slept() =>
        OperatingSystem.IsWindows() && QueryUnbiasedInterruptTime(out var ticks) ? (long)GetTickCount64() - (long)(ticks / 10_000) : 0;

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);

    // Environment.TickCount64 yerine: uykuyu saydığı belgelenmiş olan Win32 işlevi.
    [DllImport("kernel32.dll")]
    private static extern ulong GetTickCount64();
}
