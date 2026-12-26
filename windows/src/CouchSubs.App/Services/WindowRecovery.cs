// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CouchSubs.Core;
using CouchSubs.Shell;

namespace CouchSubs.App.Services;

/// <summary>
/// Ekran kartı sıfırlanınca pencerenin beyaz kalmaması (#1966). İki basamak vardır ve ikisi de yalnız sorun görülünce çalışır;
/// sorunsuz bilgisayarda pencere eskisi gibi ekran kartıyla çizilir.
/// <list type="number">
/// <item><b>Yazılımla çizim</b>: gelişmiş yazı tanıma aygıtın kaybolduğunu görünce (<see cref="GraphicsCardGuard.Lost"/>) pencereler
/// uygulama kapanana kadar işlemcide çizilir. WPF sıfırlanan karta kendisi de yeniden bağlanır; ama bu kartın sürücüsü az önce
/// kilitlendi ve pencerenin ona bağlı kalması gerekmiyor. <see cref="RenderOptions.ProcessRenderMode"/> açık pencerelerde de
/// geçerlidir: WPF'in çizim iş parçacığı değeri her çizimde okur, değiştiyse pencerelerin çizim hedeflerini yeniden kurar
/// (dotnet/wpf CComposition::ProcessComposition, UpdateRenderTargetFlags).</item>
/// <item><b>Yeniden başlatma</b>: WPF'in çizim iş parçacığı öldüyse (<see cref="WindowRecoveryRules.IsRenderThreadFailure"/>) o süreçte
/// geri gelmez: ölen bölüm sonraki komutları yok sayar, arayüzün kanalı yeniden bağlanmaz ve pencere beyaz ya da donuk kalır.
/// Uygulama bir kez (<see cref="RestartLimit"/>) yazılımla çizerek yeniden açılır; çeviri sürüyorduysa kendiliğinden başlar.</item>
/// </list>
/// </summary>
internal static partial class WindowRecovery
{
    /// <summary>Kurtarmadan sonra kendiliğinden başlatılacak çeviri; <see cref="StartupGuard.WindowRecoveryArgument"/>'ın ardından gelir.</summary>
    internal const string ResumeArgument = "--ceviriyi-surdur";
    /// <summary>Eski süreç bu sürede kapanmazsa zorla kapatılır; yeni süreç onu <see cref="StartupGuard.RecoveryWait"/> kadar bekler.</summary>
    private static readonly TimeSpan ExitLimit = TimeSpan.FromSeconds(10);

    private static bool restarting;

    /// <summary>Pencere açılmadan önce: bu açılış kurtarmaysa yazılımla çizilir.</summary>
    /// <returns>Çeviri kendiliğinden başlasın mı.</returns>
    public static bool Begin(string[] args)
    {
        if (args is not [StartupGuard.WindowRecoveryArgument, ..]) return false;
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        SubtitleLog.Write("pencere çizimi: uygulama çizim hatasından sonra yeniden açıldı, bu çalışmada yazılımla çiziliyor");
        return args.Contains(ResumeArgument);
    }

    public static void Watch(Application app, AppController controller, GraphicsCardGuard cards)
    {
        cards.Lost += () => DrawInSoftware(app.Dispatcher);
        // Pencerenin çizimi günlükte hiç görünmüyordu; ekran kartı sıfırlanınca katman değişir (2: ekran kartı, 0: yazılım).
        RenderCapability.TierChanged += (_, _) => SubtitleLog.Write($"pencere çizimi: WPF katmanı {RenderCapability.Tier >> 16} oldu");
        StartupGuard.Recover = error => Restart(error, app, controller);
    }

    /// <summary>
    /// Okuyan iş parçacığında çağrılır: arayüz o sırada karta takılmış olabilir, seçim onu beklemeden yapılır (değer WPF'te
    /// kilitle korunur). Pencereler arayüz boşalınca yeniden çizdirilir.
    /// </summary>
    internal static void DrawInSoftware(Dispatcher dispatcher)
    {
        if (RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly) return;
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        SubtitleLog.Write("pencere çizimi: ekran kartı sıfırlandı, uygulama kapanana kadar yazılımla çiziliyor");
        dispatcher.BeginInvoke(() =>
        {
            foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>().ToList())
            {
                if (source.IsDisposed || !source.CheckAccess()) continue;
                (source.RootVisual as UIElement)?.InvalidateVisual();
                InvalidateRect(source.Handle, IntPtr.Zero, erase: false);
            }
        });
    }

    /// <summary>Arayüz iş parçacığında, yakalanmamış hata işlenirken.</summary>
    /// <returns>Hata ele alındı; ileti gösterilmez.</returns>
    private static bool Restart(Exception error, Application app, AppController controller)
    {
        if (!WindowRecoveryRules.IsRenderThreadFailure(error)) return false;
        // Aynı hata yeniden başlayana kadar her çizimde yinelenir.
        if (restarting) return true;
        if (!new RestartLimit(Path.Combine(AppPaths.Data, "pencere-kurtarma.txt")).TryTake())
        {
            SubtitleLog.Write("pencere çizimi: WPF'in çizimi durdu; az önce yeniden başlatıldığı için yeniden denenmiyor");
            return false;
        }
        restarting = true;
        // Hatanın içinden çıkılınca: bu yöntem çizimin ya da düzenin ortasında çağrılmış olabilir.
        app.Dispatcher.BeginInvoke(() => RestartNow(controller));
        return true;
    }

    private static void RestartNow(AppController controller)
    {
        var resume = controller.IsRunning && !controller.DemoMode;
        SubtitleLog.Write($"pencere çizimi: WPF'in çizimi durdu, uygulama yazılımla çizerek yeniden başlatılıyor{(resume ? "; çeviri sürdürülecek" : "")}");
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            start.ArgumentList.Add(StartupGuard.WindowRecoveryArgument);
            if (resume) start.ArgumentList.Add(ResumeArgument);
            Process.Start(start)?.Dispose();
        }
        catch (Exception error)
        {
            // Yenisi açılamadı: bu süreç kapanmaz (altyazı TV'ye gitmeyi sürdürür), kullanıcı kendisi yeniden açar.
            StartupGuard.Log("Çizim hatasından sonra yeniden başlatılamadı", error);
            StartupGuard.Show(Application.Current, StartupGuard.ErrorMessage(error));
            return;
        }
        new Thread(() =>
        {
            Thread.Sleep(ExitLimit);
            Process.GetCurrentProcess().Kill();
        }) { IsBackground = true, Name = "pencere kurtarma" }.Start();
        try
        {
            // PS5/Xbox oturumu kapansın ki yeni süreç "kullanımda" yanıtı almasın; TV uygulaması açık kalır.
            controller.StopForRestart();
            controller.Dispose();
        }
        catch (Exception error)
        {
            StartupGuard.Log("Yeniden başlatmadan önce oturum kapatılamadı", error);
        }
        SubtitleLog.Flush();
        // Application.Shutdown değil: ölen çizim kanalı kapanışta aynı hatayı bir kez daha verip süreci çökertiyordu (CS-YGY2SZ).
        Environment.Exit(0);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InvalidateRect(IntPtr window, IntPtr rect, [MarshalAs(UnmanagedType.Bool)] bool erase);
}
