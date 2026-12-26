// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.InteropServices;
using CouchSubs.Core;

namespace CouchSubs.Core.Tests;

/// <summary>WPF'in çizimi durunca uygulamanın bir kez yeniden başlatılması (#1966).</summary>
public sealed class WindowRecoveryRulesTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "pencere-kurtarma-" + Guid.NewGuid());

    public void Dispose()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    /// <summary>MediaContext'in hatası: metin Windows'un dilinde, iz yöntemin adını taşır.</summary>
    private sealed class TracedException(string trace) : InvalidOperationException("İşleme iş parçacığında bir hata oluştu.")
    {
        public override string StackTrace => trace;
    }

    [Fact]
    public void Both_forms_of_the_render_thread_failure_are_recognised()
    {
        var failure = new COMException("UCEERR_RENDERTHREADFAILURE (0x88980406)", unchecked((int)0x88980406));
        Assert.True(WindowRecoveryRules.IsRenderThreadFailure(failure));
        Assert.True(WindowRecoveryRules.IsRenderThreadFailure(new InvalidOperationException("outer", failure)));
        Assert.True(WindowRecoveryRules.IsRenderThreadFailure(new TracedException(
            "   at System.Windows.Media.MediaContext.NotifyPartitionIsZombie(Int32 failureCode)\n   at System.Windows.Media.MediaContext.NotifyChannelMessage()")));
    }

    [Fact]
    public void Other_errors_do_not_restart_the_app()
    {
        Assert.False(WindowRecoveryRules.IsRenderThreadFailure(null));
        Assert.False(WindowRecoveryRules.IsRenderThreadFailure(new InvalidOperationException("render")));
        Assert.False(WindowRecoveryRules.IsRenderThreadFailure(new COMException("E_FAIL", unchecked((int)0x80004005))));
        Assert.False(WindowRecoveryRules.IsRenderThreadFailure(new TracedException("   at System.Windows.Media.MediaContext.RenderMessageHandler(Object resizedCompositionTarget)")));
    }

    [Fact]
    public void The_app_restarts_once_even_across_processes()
    {
        var now = new DateTime(2026, 12, 26, 19, 5, 0, DateTimeKind.Utc);
        var file = Path.Combine(folder, "pencere-kurtarma.txt");
        RestartLimit Launch() => new(file, () => now);
        Assert.True(Launch().TryTake());
        Assert.False(Launch().TryTake());
        now += RestartLimit.Quiet - TimeSpan.FromSeconds(1);
        Assert.False(Launch().TryTake());
        now += TimeSpan.FromSeconds(1);
        Assert.True(Launch().TryTake());
        // Saat geri alındı.
        now -= TimeSpan.FromMinutes(5);
        Assert.False(Launch().TryTake());
    }

    [Fact]
    public void Without_a_place_to_remember_it_the_app_does_not_restart()
    {
        File.WriteAllText(folder, "");
        try
        {
            Assert.False(new RestartLimit(Path.Combine(folder, "pencere-kurtarma.txt")).TryTake());
        }
        finally
        {
            File.Delete(folder);
        }
    }

    [Fact]
    public void A_broken_record_does_not_block_the_restart()
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "pencere-kurtarma.txt");
        File.WriteAllText(file, "bozuk");
        Assert.True(new RestartLimit(file).TryTake());
    }
}
