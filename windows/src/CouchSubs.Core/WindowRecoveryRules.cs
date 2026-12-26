// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;

namespace CouchSubs.Core;

/// <summary>
/// WPF'in çizim iş parçacığı bozulunca (#1966 "pencere beyaz kaldı") uygulamanın yeniden başlatılma kuralı. Karar burada, uygulaması
/// CouchSubs.App'teki WindowRecovery'de.
/// </summary>
public static class WindowRecoveryRules
{
    /// <summary>UCEERR_RENDERTHREADFAILURE (WGXERR_UCE_RENDERTHREADFAILURE).</summary>
    public const int RenderThreadFailure = unchecked((int)0x88980406);

    /// <summary>
    /// Hata, çizim iş parçacığının öldüğünü mü söylüyor. WPF bunu iki yoldan bildirir: arayüzün çizime eşlenen çağrısı bu
    /// HRESULT ile COMException verir (HwndTarget.UpdateWindowSettings, Channel.SyncFlush) ya da MediaContext, ölen bölümün
    /// iletisini InvalidOperationException'a ya da OutOfMemoryException'a çevirir. İkincisinin metni Windows'un dilinde
    /// olduğu için yöntemin adına bakılır (dotnet/wpf MediaContext.NotifyPartitionIsZombie).
    /// </summary>
    public static bool IsRenderThreadFailure(Exception? error)
    {
        for (; error is not null; error = error.InnerException)
            if (error.HResult == RenderThreadFailure || error.StackTrace?.Contains("NotifyPartitionIsZombie", StringComparison.Ordinal) == true)
                return true;
        return false;
    }
}

/// <summary>
/// Kendiliğinden yeniden başlatmanın sınırı: <see cref="Quiet"/> içinde en çok bir kez. Son zaman diskte durur; yeniden açılan
/// uygulama da aynı hataya düşerse döngü olmaz, hata iletisi eskisi gibi gösterilir.
/// </summary>
public sealed class RestartLimit(string file, Func<DateTime>? utcNow = null)
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(30);

    /// <summary>Hak varsa harcar. Yazılamazsa hak yoktur: sınır tutulamadan yeniden başlatılmaz.</summary>
    public bool TryTake()
    {
        var now = utcNow?.Invoke() ?? DateTime.UtcNow;
        try
        {
            // Saat geri alındıysa (gelecekteki kayıt) da beklenir: fark mutlak alınır.
            if (File.Exists(file)
                && DateTime.TryParse(File.ReadAllText(file), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
                && (now - last.ToUniversalTime()).Duration() < Quiet) return false;
            if (Path.GetDirectoryName(Path.GetFullPath(file)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            File.WriteAllText(file, now.ToString("O", CultureInfo.InvariantCulture));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
