// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.RegularExpressions;

namespace CouchSubs.Shell.Tests;

/// <summary>Xbox karesinin okunmadan önce indirildiği genişlik (#1958): ölçüme göre büyür, zorlanınca iner, gidip gelmez.</summary>
public class XboxFrameWidthTests
{
    private const long Step = 10_000;

    private static XboxFrameWidth.Window Window(double encode, double decode = 8, double interval = 100, int late = 0, bool worker = true, int frames = 70) =>
        new(frames, encode, decode, interval, late, worker);

    /// <summary>Aynı ölçümü 10 sn arayla <paramref name="count"/> kez verir; her ölçümden sonraki genişlik.</summary>
    private static List<int> Feed(XboxFrameWidth width, ref long now, int count, XboxFrameWidth.Window window)
    {
        var seen = new List<int>();
        for (var i = 0; i < count; i++)
        {
            now += Step;
            width.Report(window, now);
            seen.Add(width.Width);
        }
        return seen;
    }

    private static XboxFrameWidth Connected(out long now)
    {
        now = 1_000_000;
        var width = new XboxFrameWidth();
        width.Connected(now);
        Assert.Equal(1280, width.Width);
        return width;
    }

    [Fact]
    public void FastComputerRisesStepByStepAndStays()
    {
        var width = Connected(out var now);
        Assert.Equal([1600, 1920, 1920, 1920], Feed(width, ref now, 4, Window(encode: 12, decode: 6)));
    }

    /// <summary>Kullanıcı günlüğü CS-2ZHRB3: 1280'de kodlama ort 74,6 ms; büyük kare hattı doldurur.</summary>
    [Fact]
    public void SlowEncoderStaysAt1280()
    {
        var width = Connected(out var now);
        Assert.All(Feed(width, ref now, 30, Window(encode: 74.6, decode: 14)), w => Assert.Equal(1280, w));
    }

    /// <summary>Orta bilgisayar (günlüklerin çoğu: 1280'de kodlama ort 30 ms) 1600'de kalır, süreler piksel sayısıyla artarken inip çıkmaz.</summary>
    [Fact]
    public void MiddleComputerSettlesWithoutBouncing()
    {
        var width = Connected(out var now);
        var seen = new List<int>();
        for (var i = 0; i < 60; i++)
        {
            var pixels = width.Width * (double)width.Width / (1280 * 1280);
            seen.AddRange(Feed(width, ref now, 1, Window(encode: 30 * pixels, decode: 11 * pixels, interval: 120)));
        }
        Assert.All(seen, w => Assert.Equal(1600, w));
    }

    /// <summary>Okuma ya da işlemci kareleri zaten seyreltiyorsa (FrameCadence) kare büyümez; 250 ms'ye çıkarsa iner.</summary>
    [Fact]
    public void BusyComputerDoesNotRiseAndDropsWhenOverloaded()
    {
        var width = Connected(out var now);
        Assert.All(Feed(width, ref now, 5, Window(encode: 10, interval: 166)), w => Assert.Equal(1280, w));
        Feed(width, ref now, 2, Window(encode: 10));
        Assert.Equal(1920, width.Width);
        // Yoğun ama dolu değil: olduğu yerde kalır.
        Assert.All(Feed(width, ref now, 5, Window(encode: 10, interval: 200)), w => Assert.Equal(1920, w));
        Assert.Equal([1600, 1280, 1280], Feed(width, ref now, 3, Window(encode: 10, interval: 250)));
    }

    [Fact]
    public void SlowPipeDropsOneStepAndWaitsBeforeRisingAgain()
    {
        var width = Connected(out var now);
        Feed(width, ref now, 2, Window(encode: 10));
        Assert.Equal([1600], Feed(width, ref now, 1, Window(encode: 95, decode: 12)));
        // 60 sn boyunca büyümez.
        Assert.Equal([1600, 1600, 1600, 1600, 1600, 1920], Feed(width, ref now, 6, Window(encode: 10)));
    }

    /// <summary>Kare onayı 250 ms gecikince Xbox görüntüyü kapatabilir (#1314): doğrudan 1280'e; yinelenirse bekleme uzar.</summary>
    [Fact]
    public void LateAcknowledgementDropsTo1280AndTheHoldDoubles()
    {
        var width = Connected(out var now);
        long Held()
        {
            Feed(width, ref now, 1, Window(encode: 10, late: 1));
            Assert.Equal(1280, width.Width);
            var since = now;
            while (width.Width == 1280) Feed(width, ref now, 1, Window(encode: 10));
            return now - since;
        }
        Feed(width, ref now, 2, Window(encode: 10));
        Assert.Equal(1920, width.Width);
        Assert.Equal(60_000, Held());
        Assert.Equal(120_000, Held());
        Assert.Equal(240_000, Held());
        // Beş dakika sorunsuz sürünce bekleme başa döner.
        Feed(width, ref now, 32, Window(encode: 10));
        Assert.Equal(60_000, Held());
    }

    [Fact]
    public void HoldHasAnUpperLimit()
    {
        var width = Connected(out var now);
        for (var i = 0; i < 12; i++)
        {
            while (width.Width == 1280) Feed(width, ref now, 1, Window(encode: 10));
            Feed(width, ref now, 1, Window(encode: 10, late: 2));
        }
        var since = now;
        while (width.Width == 1280) Feed(width, ref now, 1, Window(encode: 10));
        Assert.Equal(XboxFrameWidth.MaxHoldMs, now - since);
    }

    /// <summary>Worker yoksa JPEG'i kare onaylarını gönderen iş parçacığı kodlar: kare hep 1280.</summary>
    [Fact]
    public void MainThreadEncodingIsNeverWiderThan1280()
    {
        var width = Connected(out var now);
        Assert.All(Feed(width, ref now, 10, Window(encode: 0, worker: false)), w => Assert.Equal(1280, w));
        Feed(width, ref now, 2, Window(encode: 10));
        Assert.Equal(1920, width.Width);
        Assert.Equal([1280], Feed(width, ref now, 1, Window(encode: 0, worker: false)));
    }

    /// <summary>Görüntü değişmezken (az kare) ölçüm sayılmaz.</summary>
    [Fact]
    public void TooFewFramesDecideNothing()
    {
        var width = Connected(out var now);
        Assert.All(Feed(width, ref now, 5, Window(encode: 5, frames: 19)), w => Assert.Equal(1280, w));
        Assert.All(Feed(width, ref now, 5, Window(encode: 0, decode: 0, interval: 0, frames: 0)), w => Assert.Equal(1280, w));
    }

    /// <summary>Büyük karede kopan bağlantının yenisi 1280'den başlar ve hemen büyümez.</summary>
    [Fact]
    public void NewConnectionStartsAt1280AndWaits()
    {
        var width = Connected(out var now);
        Feed(width, ref now, 2, Window(encode: 10));
        width.Connected(now);
        Assert.Equal(1280, width.Width);
        Assert.Equal([1280, 1280, 1280, 1280, 1280, 1600], Feed(width, ref now, 6, Window(encode: 10)));
    }

    [Fact]
    public void ChangeIsExplainedInTheLog()
    {
        var width = Connected(out var now);
        Assert.Equal("kare genişliği 1280 → 1600 (kare hattı yetişiyor: kodlama ort 12.0 ms, çözme ort 6.5 ms, kare aralığı 101 ms, 250 ms'yi aşan onay 0)",
            width.Report(Window(encode: 12, decode: 6.5, interval: 101), now + Step));
        Assert.Contains("1600 → 1280 (kare onayı gecikti:", width.Report(Window(encode: 12, late: 1), now + 2 * Step));
        Assert.Null(width.Report(Window(encode: 12, late: 1), now + 3 * Step));
    }

    /// <summary>Sayfadaki sınırlar uygulamanın basamaklarıyla aynı; yedek yol (Worker yok) başlangıç genişliğinde kalır.</summary>
    [Fact]
    public void PageUsesTheSameLimits()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "windows", "xbox-bridge", "player.html"))) folder = folder.Parent;
        Assert.NotNull(folder);
        var page = File.ReadAllText(Path.Combine(folder.FullName, "windows", "xbox-bridge", "player.html"));
        var limits = Regex.Match(page, @"BASE_FRAME_WIDTH = (\d+), MAX_FRAME_WIDTH = (\d+);");
        Assert.True(limits.Success);
        Assert.Equal(XboxFrameWidth.Steps[0], int.Parse(limits.Groups[1].Value));
        Assert.Equal(XboxFrameWidth.Steps[^1], int.Parse(limits.Groups[2].Value));
        Assert.Contains("(worker ? frameWidth : BASE_FRAME_WIDTH) / video.videoWidth", page);
        // Günlükteki "kalite %…" sayfanın kullandığı kalitedir.
        var quality = Regex.Match(page, @"JPEG_QUALITY = 0\.(\d+);");
        Assert.Contains($"kalite %{quality.Groups[1].Value})", XboxPlayerPipe.FrameFormat(1280, 720, "?", 5120));
    }
}
