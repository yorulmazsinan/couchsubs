// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CouchSubs.App.Services;
using Xunit.Abstractions;

namespace CouchSubs.App.Tests;

/// <summary>
/// #1966: açık pencere çalışırken yazılımla çizime geçince çizilmeyi sürdürüyor mu. Renk ekrandan okunur, bu yüzden masaüstünü
/// kullanan öbür testlerle aynı anda koşmaz. Ekran kartının sıfırlanması burada denenemez.
/// </summary>
[Collection(Desktop)]
public sealed class WindowRecoveryTests(ITestOutputHelper output)
{
    internal const string Desktop = "masaüstü";
    private const uint Blue = 0xFF0000, Green = 0x00FF00, Red = 0x0000FF;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr context);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr context, int x, int y);

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // Altyazı penceresi ve yerinde çeviri katmanı gibi saydam (katmanlı) pencere.
    public void AnOpenWindowKeepsDrawingAfterSwitchingToSoftware(bool layered) => OnStaThread(() =>
    {
        var window = new Window
        {
            Left = 40, Top = 40, Width = 300, Height = 200, Topmost = true, ShowActivated = false, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = layered, Background = Brushes.Red,
        };
        try
        {
            window.Show();
            Eventually(() => Pixel(window) == Red, () => $"pencere çizilmedi: {Pixel(window):x6}");
            output.WriteLine($"WPF katmanı {RenderCapability.Tier >> 16}");
            Assert.Equal(RenderMode.Default, RenderOptions.ProcessRenderMode);

            // Uygulamadaki gibi başka iş parçacığından.
            var dispatcher = window.Dispatcher;
            Task.Run(() => WindowRecovery.DrawInSoftware(dispatcher)).Wait();
            Assert.Equal(RenderMode.SoftwareOnly, RenderOptions.ProcessRenderMode);
            window.Background = Brushes.Lime;
            Eventually(() => Pixel(window) == Green, () => $"yazılıma geçince çizim durdu: {Pixel(window):x6}");
            window.Width = 340;
            window.Background = Brushes.Blue;
            Eventually(() => Pixel(window) == Blue, () => $"boyutu değişince çizilmedi: {Pixel(window):x6}");
        }
        finally
        {
            window.Close();
            RenderOptions.ProcessRenderMode = RenderMode.Default;
        }
    });

    [Fact]
    public void OnlyARecoveryLaunchDrawsInSoftware() => OnStaThread(() =>
    {
        try
        {
            Assert.False(WindowRecovery.Begin([]));
            Assert.False(WindowRecovery.Begin([WindowRecovery.ResumeArgument]));
            Assert.Equal(RenderMode.Default, RenderOptions.ProcessRenderMode);
            Assert.False(WindowRecovery.Begin([StartupGuard.WindowRecoveryArgument]));
            Assert.Equal(RenderMode.SoftwareOnly, RenderOptions.ProcessRenderMode);
            Assert.True(WindowRecovery.Begin([StartupGuard.WindowRecoveryArgument, WindowRecovery.ResumeArgument]));
        }
        finally
        {
            RenderOptions.ProcessRenderMode = RenderMode.Default;
        }
    });

    /// <summary>Pencerenin içinden bir noktanın ekrandaki rengi (BGR).</summary>
    private static uint Pixel(Window window)
    {
        var point = new Point { X = 60, Y = 60 };
        ClientToScreen(new WindowInteropHelper(window).Handle, ref point);
        var context = GetDC(IntPtr.Zero);
        try { return GetPixel(context, point.X, point.Y); }
        finally { ReleaseDC(IntPtr.Zero, context); }
    }

    private static void Eventually(Func<bool> condition, Func<string> message)
    {
        for (var watch = Stopwatch.StartNew(); !condition(); Pump(50))
            if (watch.ElapsedMilliseconds > 10_000) Assert.Fail(message());
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void OnStaThread(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
