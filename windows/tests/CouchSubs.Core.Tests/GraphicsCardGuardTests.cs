// SPDX-License-Identifier: AGPL-3.0-only

using CouchSubs.Core;

namespace CouchSubs.Core.Tests;

/// <summary>Kilitlenen ya da sıfırlanan ekran kartının bırakılması (#1966).</summary>
[Collection(nameof(SubtitleLog))]
public sealed class GraphicsCardGuardTests : IDisposable
{
    private static readonly GraphicsCard Card = new("10de:28e0", "NVIDIA GeForce RTX 4060 Laptop GPU", "32.0.15.9186");
    private readonly string folder = Path.Combine(Path.GetTempPath(), "ekran-karti-" + Guid.NewGuid());
    private string File => Path.Combine(folder, "ekran-karti.json");
    private long awake = 1_000_000, slept;
    private DateTime now = new(2026, 12, 26, 19, 5, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    /// <summary>Uygulamanın yeni bir çalışması: aynı dosya, boş bellek.</summary>
    private GraphicsCardGuard Launch() => new(File, () => awake, () => slept, () => now);

    /// <summary>ONNX Runtime 1.24.4'ün DirectML hatası (WIL biçimi); açıklama Windows'un dilinde.</summary>
    [Theory]
    [InlineData("887A0005 GPU cihaz örneği askıya alındı.", DeviceLoss.Removed)]
    [InlineData("887A0006 The GPU will not respond to more commands.", DeviceLoss.Hung)]
    [InlineData("887A0007 The GPU will not respond to more commands.", DeviceLoss.Reset)]
    [InlineData("887a0020 Unknown error", DeviceLoss.DriverError)]
    [InlineData("0x887A0006", DeviceLoss.Hung)]
    [InlineData("8007000E Not enough memory resources are available.", null)]
    [InlineData("887A0001 The application made a call that is invalid.", null)]
    public void The_loss_is_read_from_the_code_in_the_onnx_message(string tail, DeviceLoss? loss)
    {
        var message = @"[ErrorCode:RuntimeException] Non-zero status code returned while running DmlFusedNode_0_0 node. Status Message: "
                      + @"D:\a\_work\1\s\onnxruntime\core\providers\dml\DmlExecutionProvider\src\CommandQueue.cpp(29)\onnxruntime.DLL!"
                      + "00007FF8887A0006: (caller: 00007FF8A21C0D02) Exception(3) tid(5a4) " + tail;
        Assert.Equal(loss, DeviceLosses.Find(message));
        Assert.Equal(loss, DeviceLosses.Find(new InvalidOperationException("read", new IOException(message)), ms: 90));
    }

    [Fact]
    public void An_error_without_a_code_counts_only_after_an_endless_read()
    {
        var error = new InvalidOperationException("bad input");
        Assert.Null(DeviceLosses.Find(error, AdvancedReaderGuard.EndlessReadMs - 1));
        Assert.Equal(DeviceLoss.Unknown, DeviceLosses.Find(error, AdvancedReaderGuard.EndlessReadMs));
    }

    /// CS-YGY2SZ: 15 sn'lik okuma, ardından kartın sıfırlanması; ONNX Runtime genel DEVICE_REMOVED kodunu iletir.
    [Fact]
    public void A_hung_card_is_never_used_again_not_even_after_a_restart()
    {
        var guard = Launch();
        Assert.True(guard.Allows(Card, out _));
        // Karar okuma daha sürerken yazılır: kullanıcı donan uygulamayı kapatabilir.
        var verdict = guard.Trouble(Card, loss: null, 10_012, running: true);
        Assert.True(verdict.First);
        Assert.False(Launch().Allows(Card, out var why));
        Assert.Contains("10012 ms süren okuma", why);

        // Kaybın kodu sonradan gelir: yalnız günlüğe yazılır.
        var late = guard.Trouble(Card, DeviceLoss.Removed, 15_340);
        Assert.False(late.First);
        Assert.Equal("gelişmiş yazı tanıma: ekran kartı sıfırlandı (DEVICE_REMOVED, okuma 15340 ms), NVIDIA GeForce RTX 4060 Laptop GPU, "
                     + "sürücü 32.0.15.9186; kart zaten bırakılmıştı", late.Line);
        now = now.AddYears(1);
        Assert.False(Launch().Allows(Card, out _));
    }

    [Theory]
    [InlineData(DeviceLoss.Hung, 2_300)]
    [InlineData(DeviceLoss.DriverError, 60)]
    [InlineData(DeviceLoss.Removed, 15_000)]
    [InlineData(DeviceLoss.Unknown, 15_000)]
    public void A_loss_caused_by_our_reads_is_permanent_the_first_time(DeviceLoss loss, long ms)
    {
        var verdict = Launch().Trouble(Card, loss, ms);
        Assert.Contains($"({loss.Name()}, okuma {ms} ms), {Card.Name}, sürücü {Card.Driver}; bundan sonra işlemcide", verdict.Line);
        Assert.False(Launch().Allows(Card, out _));
    }

    [Fact]
    public void A_single_external_loss_is_forgiven_after_a_restart_and_a_repeated_one_is_not()
    {
        var first = Launch();
        Assert.Contains("ilk kez, uygulama kapanana kadar işlemcide", first.Trouble(Card, DeviceLoss.Removed, 90).Line);
        // Aynı süreçte kart yeniden açılmaz: iki çökme de sıfırlanan kartta yeni oturumun ilk okumasındaydı.
        Assert.False(first.Allows(Card, out _));

        now = now.AddDays(29);
        var second = Launch();
        Assert.True(second.Allows(Card, out _));
        Assert.Contains("bundan sonra işlemcide", second.Trouble(Card, DeviceLoss.Reset, 90).Line);
        Assert.False(Launch().Allows(Card, out _));
    }

    [Fact]
    public void External_losses_far_apart_never_add_up()
    {
        for (var i = 0; i < 4; i++)
        {
            Assert.Contains("ilk kez", Launch().Trouble(Card, DeviceLoss.Removed, 90).Line);
            now = now.Add(GraphicsCardGuard.RepeatWindow).AddMinutes(1);
        }
        Assert.True(Launch().Allows(Card, out _));
    }

    [Theory]
    [InlineData(DeviceLoss.Removed, 90)]
    [InlineData(DeviceLoss.Hung, 90)]
    [InlineData(null, 12_000)]
    public void A_loss_right_after_waking_up_is_not_remembered(DeviceLoss? loss, long ms)
    {
        for (var night = 0; night < 3; night++)
        {
            var guard = Launch();
            guard.Reading();
            // Okuma sürerken 8 saat uyundu; okumanın süresi yalnız uyanık geçen süredir.
            slept += 8 * 3_600_000;
            awake += ms;
            Assert.Contains("uykudan yeni uyanmıştı, kalıcı sayılmadı", guard.Trouble(Card, loss, ms).Line);
            Assert.False(guard.Allows(Card, out _));
            Assert.True(Launch().Allows(Card, out _));
        }
    }

    [Fact]
    public void The_wake_up_grace_ends()
    {
        var guard = Launch();
        guard.Resumed();
        awake += GraphicsCardGuard.WakeGraceMs + 1 + 90;
        guard.Reading();
        Assert.Contains("bundan sonra işlemcide", guard.Trouble(Card, DeviceLoss.Hung, 90).Line);
    }

    /// Okuma uyanıştan hemen sonra başladı ama sonuç geç geldi: ölçü okumanın başlangıcıdır.
    [Fact]
    public void A_long_read_that_began_right_after_waking_up_is_forgiven()
    {
        var guard = Launch();
        guard.Resumed();
        awake += 55_000 + 12_000;
        Assert.Contains("kalıcı sayılmadı", guard.Trouble(Card, loss: null, 12_000, running: true).Line);
    }

    [Fact]
    public void Clock_jitter_is_not_sleep()
    {
        var guard = Launch();
        for (var i = 0; i < 100; i++)
        {
            slept += 16;
            awake += 100;
            guard.Reading();
        }
        Assert.Contains("bundan sonra işlemcide", guard.Trouble(Card, DeviceLoss.Hung, 90).Line);
    }

    [Fact]
    public void A_new_driver_or_another_card_is_tried_again()
    {
        Launch().Trouble(Card, DeviceLoss.Hung, 15_000);
        Assert.True(Launch().Allows(Card with { Driver = "32.0.15.9201" }, out _));
        Assert.True(Launch().Allows(new GraphicsCard("8086:a788", "Intel(R) UHD Graphics", Card.Driver), out _));
        Assert.False(Launch().Allows(Card, out _));
    }

    /// Ayarda okuyucu yeniden seçildi: önceki çalışmanın kararı hemen silinir, bu çalışmada bırakılan kart sonraki açılışta denenir.
    [Fact]
    public void Choosing_the_reader_again_forgets_the_card()
    {
        var guard = Launch();
        guard.Trouble(Card, DeviceLoss.Hung, 15_000);
        var next = Launch();
        Assert.False(next.Allows(Card, out _));
        next.Forget();
        Assert.True(next.Allows(Card, out _));
        Assert.True(Launch().Allows(Card, out _));

        guard.Forget();
        Assert.False(guard.Allows(Card, out var why));
        Assert.Equal("ekran kartı bu çalışmada bırakıldı", why);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"cards\":")]
    [InlineData("{\"Card\":1}")]
    [InlineData("[null,{\"Avoid\":true},{\"Card\":\"10de:28e0\"}]")]
    [InlineData("null")]
    public void A_broken_file_is_ignored_and_rewritten(string text)
    {
        Directory.CreateDirectory(folder);
        System.IO.File.WriteAllText(File, text);
        var guard = Launch();
        Assert.True(guard.Allows(Card, out _));
        guard.Trouble(Card, DeviceLoss.Hung, 15_000);
        Assert.False(Launch().Allows(Card, out _));
        Assert.Equal(["ekran-karti.json"], Directory.GetFiles(folder).Select(Path.GetFileName));
    }

    [Fact]
    public void An_unwritable_file_still_decides_for_this_run()
    {
        // Klasörün yerinde dosya var: yazılamaz.
        System.IO.File.WriteAllText(folder, "");
        try
        {
            var guard = Launch();
            Assert.Contains("dosyaya yazılamadı", guard.Trouble(Card, DeviceLoss.Hung, 15_000).Line);
            Assert.False(guard.Allows(Card, out _));
        }
        finally
        {
            System.IO.File.Delete(folder);
        }
    }

    /// Pencere yalnız kart gerçekten kaybolunca yazılımla çizilir; yavaş kalan sağlam kartta çizim değişmez.
    [Fact]
    public void The_window_is_told_once_and_only_when_the_device_is_lost()
    {
        var guard = Launch();
        var lost = 0;
        guard.Lost += () => lost++;
        guard.Trouble(Card, loss: null, 12_000, running: true);
        Assert.Equal(0, lost);
        guard.Trouble(Card, DeviceLoss.Removed, 16_000);
        guard.Trouble(Card, DeviceLoss.Removed, 5);
        Assert.Equal(1, lost);
    }
}
