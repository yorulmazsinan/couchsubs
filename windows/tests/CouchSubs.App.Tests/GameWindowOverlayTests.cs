// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using CouchSubs.App.Services;
using CouchSubs.App.Views;
using CouchSubs.Core;
using CouchSubs.Shell;
using Xunit.Abstractions;

namespace CouchSubs.App.Tests;

/// <summary>
/// CS-BZR3ZC: yerinde çevirilerin katmanı, başka bir sürecin öndeki tam ekran penceresinin üstünde gerçekten görünüyor mu.
/// Oyun penceresi ayrı bir süreçtir (PowerShell'in WinForms penceresi), öne fareyle tıklanarak alınır; Z sırası Win32'den,
/// görünen renk ekrandan okunur. Etkileşimli masaüstü ister (GitHub'ın windows-latest koşucusunda var); Mac'te yalnız
/// derlenir.
/// </summary>
[Collection(WindowRecoveryTests.Desktop)]
public sealed class GameWindowOverlayTests(ITestOutputHelper output)
{
    private const uint Blue = 0xFF0000, Green = 0x00FF00, Red = 0x0000FF;
    private const uint GwHwndNext = 2, SrcCopy = 0x00CC0020, CaptureBlt = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr parent);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extra);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr context);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr context, int x, int y);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr context);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr context, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr context, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr context);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int left, int top, uint operation);

    /// <summary>Tam ekran oyun öndeyken çeviri görünür; oyunun kendini yeniden öne alması onu bir an bile örtmez.</summary>
    [Fact]
    public void LayerStaysVisibleOverTheFullScreenGameInFront() => OnStaThread(() =>
    {
        using var game = new Game(output, Blue, topmost: false);
        using var layer = new Layer(game);
        Eventually(() => Pixel() == Red, "çeviri görünmedi");
        // Yoklama çalışmadan (ileti döngüsü durur) oyun yeniden öne alınır: katman hâlâ üstte olmalı.
        game.Raise();
        Thread.Sleep(300);
        Assert.True(layer.IsAbove(game.Window), "oyun yeniden öne alınınca katman altta kaldı");
        Assert.Equal(Red, Pixel());
        Eventually(() => layer.Overlay.Status is { Foreground: GameLayerForeground.Game, GameFullScreen: true, LayerTopmost: true, LayerAbove: true, Items: 1 },
            () => "durum: " + layer.Overlay.Status?.Line);
    });

    /// <summary>Oyun penceresi "her zaman üstte" ve kendini yeniden en üste alıyor: katman yine onun üstüne çıkar.</summary>
    [Fact]
    public void LayerIsAboveAnAlwaysOnTopGame() => OnStaThread(() =>
    {
        using var game = new Game(output, Blue, topmost: true);
        using var layer = new Layer(game);
        Eventually(() => Pixel() == Red, "çeviri görünmedi");
        game.Raise();
        Eventually(() => layer.IsAbove(game.Window) && Pixel() == Red, "oyun yeniden en üste alınınca katman altta kaldı");
        Eventually(() => layer.Overlay.Status is { GameTopmost: true, LayerAbove: true }, () => "durum: " + layer.Overlay.Status?.Line);
    });

    /// <summary>
    /// Başka bir programın penceresi öne gelince çeviri onun üstüne çizilmez: katman oyun penceresinin hemen üstüne iner.
    /// Oyuna dönülünce yeniden her zaman üstte.
    /// </summary>
    [Fact]
    public void LayerGoesBehindAnotherProgramInFront() => OnStaThread(() =>
    {
        using var game = new Game(output, Blue, topmost: false);
        using var layer = new Layer(game);
        Eventually(() => Pixel() == Red, "çeviri görünmedi");
        using (var other = new Game(output, Green, topmost: false, share: 0.7))
        {
            Eventually(() => Pixel() == Green, "çeviri öndeki başka programın üstüne çizildi");
            Eventually(() => !IsTopmost(layer.Handle) && layer.IsAbove(game.Window) && IsAbove(other.Window, layer.Handle), "Z sırası");
            // Yerine oturdu: sıra her yoklamada yeniden değişmez.
            for (var i = 0; i < 10; i++)
            {
                Pump(100);
                Assert.False(IsTopmost(layer.Handle));
                Assert.Equal(Green, Pixel());
            }
            Assert.Equal(GameLayerForeground.Other, layer.Overlay.Status?.Foreground);
        }
        game.Click();
        Eventually(() => Pixel() == Red && layer.Overlay.Status is { Foreground: GameLayerForeground.Game, LayerTopmost: true }, "oyuna dönülünce çeviri görünmedi");
    });

    /// <summary>Oyun penceresi her zaman üstte ve kendini durmadan yeniden öne alıyor: katman her seferinde üstüne döner.</summary>
    [Fact]
    public void LayerReturnsAboveAGameThatKeepsRaisingItself() => OnStaThread(() =>
    {
        using var game = new Game(output, Blue, topmost: true, raiseEveryMs: 400);
        using var layer = new Layer(game);
        Eventually(() => Pixel() == Red, "çeviri görünmedi");
        int seen = 0, samples = 0;
        for (var watch = Stopwatch.StartNew(); watch.ElapsedMilliseconds < 4000; samples++)
        {
            Pump(20);
            if (Pixel() == Red) seen++;
        }
        output.WriteLine($"{samples} bakışın {seen} tanesinde çeviri görünüyor");
        Assert.True(seen >= samples * 0.5, $"{samples} bakışın yalnız {seen} tanesinde çeviri görünüyor");
    });

    /// <summary>Yazı kalkıp yeniden gelince (menü kapanıp açıldı) katman her seferinde yerinde ve doğru boyda görünür.</summary>
    [Fact]
    public void LayerComesBackInPlaceAfterEveryHide() => OnStaThread(() =>
    {
        using var game = new Game(output, Blue, topmost: false);
        using var layer = new Layer(game);
        for (var round = 0; round < 6; round++)
        {
            Eventually(() => Pixel() == Red, $"{round}. turda çeviri görünmedi");
            Eventually(() => InPlace(layer.Overlay.Status), () => "yeri yanlış: " + layer.Overlay.Status?.Line);
            // Kutu karenin %30-70'i: katmanın içeriği pencerenin bütününe yayılmış olmalı.
            Assert.Equal((Red, Red), (Pixel(0.33, 0.35), Pixel(0.67, 0.65)));
            Assert.Equal((Blue, Blue), (Pixel(0.2, 0.5), Pixel(0.8, 0.5)));
            layer.Clear();
            Eventually(() => Pixel() == Blue, $"{round}. turda çeviri kalkmadı");
            layer.Draw();
        }
    });

    /// <summary>
    /// Uçtan uca: sunucunun gönderdiği ekran yazısı, altyazı bu bilgisayarda ve görüntü bir pencereden okunurken gerçek
    /// altyazı penceresinden geçip oyun penceresinin üstünde çizilir.
    /// </summary>
    [Fact]
    public void ScreenTextFromTheServerIsDrawnOverTheGame() => OnStaThread(() =>
    {
        using var game = new Game(output, Blue, topmost: false);
        GetWindowRect(game.Window, out var rect);
        CapturedWindow.Delivered(game.Window, rect.Right - rect.Left, rect.Bottom - rect.Top);
        var controller = ScreenRenderer.Demo(OnboardingStep.Done);
        controller.Settings = controller.Settings with
        {
            Output = SubtitleOutput.Computer, FrameSource = FrameSource.CaptureWindow, InPlaceOverGameWindow = true,
        };
        typeof(AppController).GetProperty(nameof(AppController.IsRunning))!.GetSetMethod(nonPublic: true)!.Invoke(controller, [true]);
        var server = (SubtitleServer)typeof(AppController)
            .GetField("server", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(controller)!;
        var window = SubtitleOverlayWindow.Attach(controller);
        try
        {
            var measured = new TextPaint("#FF0000", 0.2, Card.Box);
            ScreenTranslation.Item[] kinds =
            [
                Card,
                // Kareden ölçülmüş yazının üstünü örten kutu ve örtmeyen, yanına yazılan Türkçe.
                Card with { Paint = measured },
                Card with { Paint = measured with { Mode = PaintMode.Beside, Spot = Card.Box }, Style = new PhoneTextStyle("#000000", "#FFFFFF") },
            ];
            for (var round = 0; round < kinds.Length; round++)
            {
                server.SendRegion("auto-1", Card.Translation, Card.Box, null, null, [kinds[round]]);
                Eventually(AnythingDrawn, $"{round}. ekran yazısı çizilmedi");
                server.SendRegion("auto-1", "", null);
                Eventually(() => !AnythingDrawn(), $"{round}. ekran yazısı kalkmadı");
            }
        }
        finally
        {
            window.Detach();
            CapturedWindow.Ended(game.Window);
        }
    });

    /// <summary>
    /// Kartın yerinde oyunun mavisinden başka renk var mı. Ekran bir kez belleğe kopyalanır: ekrandan tek tek okunan her
    /// piksel milisaniyeler sürüyor.
    /// </summary>
    private static bool AnythingDrawn()
    {
        int left = (int)(GetSystemMetrics(0) * 0.32), top = (int)(GetSystemMetrics(1) * 0.4);
        int width = (int)(GetSystemMetrics(0) * 0.36), height = (int)(GetSystemMetrics(1) * 0.2);
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var previous = SelectObject(memory, bitmap);
        try
        {
            Assert.True(BitBlt(memory, 0, 0, width, height, screen, left, top, SrcCopy | CaptureBlt));
            for (var y = 0; y < height; y += 8)
                for (var x = 0; x < width; x += 4)
                    if (GetPixel(memory, x, y) != Blue) return true;
            return false;
        }
        finally
        {
            _ = SelectObject(memory, previous);
            _ = DeleteObject(bitmap);
            _ = DeleteDC(memory);
            _ = ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static bool InPlace(GameLayerState? state) =>
        state is { Layer: { } layer, Target: { } target, LayerCloaked: false, Content: null } && GameLayerOrder.InPlace(layer, target);

    /// <summary>Karenin ortasında, bütünüyle kırmızı bir çeviri kutusu.</summary>
    private static readonly ScreenTranslation.Item Card = new("KART", "KART", new TextBox(0.3, 0.3, 0.7, 0.7), 0.2)
    {
        Look = new TextLook(true, false, "center", true, true),
        Style = new PhoneTextStyle("#FF0000", "#FF0000"),
    };

    /// <summary>Gerçek katman, ortasında kırmızı bir çeviri kutusuyla.</summary>
    private sealed class Layer : IDisposable
    {
        private readonly IntPtr source;

        public Layer(Game game)
        {
            source = game.Window;
            GetWindowRect(source, out var rect);
            CapturedWindow.Delivered(source, rect.Right - rect.Left, rect.Bottom - rect.Top);
            Overlay = new GameWindowOverlay();
            Overlay.Follow(true);
            Draw();
        }

        public void Draw() => Overlay.Show(null, [Card], null);
        public void Clear() => Overlay.Show(null, [], null);

        public GameWindowOverlay Overlay { get; }
        public IntPtr Handle => new WindowInteropHelper(Overlay).Handle;
        public bool IsAbove(IntPtr window) => GameWindowOverlayTests.IsAbove(Handle, window);

        public void Dispose()
        {
            Overlay.Detach();
            CapturedWindow.Ended(source);
        }
    }

    /// <summary>Ayrı süreçte kenarsız, tek renk pencere: tam ekran ya da ortada; açılınca tıklanıp öne alınır.</summary>
    private sealed class Game : IDisposable
    {
        private readonly Process process;
        private readonly double share;

        public Game(ITestOutputHelper output, uint color, bool topmost, double share = 1, int raiseEveryMs = 0)
        {
            this.share = share;
            var watch = Stopwatch.StartNew();
            var script = $$"""
                Add-Type -AssemblyName System.Windows.Forms
                $screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
                $form = New-Object System.Windows.Forms.Form
                $form.FormBorderStyle = 'None'
                $form.StartPosition = 'Manual'
                $form.ShowInTaskbar = $false
                $form.Width = [int]($screen.Width * {{share.ToString(System.Globalization.CultureInfo.InvariantCulture)}})
                $form.Height = [int]($screen.Height * {{share.ToString(System.Globalization.CultureInfo.InvariantCulture)}})
                $form.Left = [int](($screen.Width - $form.Width) / 2)
                $form.Top = [int](($screen.Height - $form.Height) / 2)
                $form.BackColor = [System.Drawing.ColorTranslator]::FromWin32({{color}})
                $form.TopMost = ${{(topmost ? "true" : "false")}}
                if ({{raiseEveryMs}} -gt 0) {
                    $timer = New-Object System.Windows.Forms.Timer
                    $timer.Interval = {{Math.Max(1, raiseEveryMs)}}
                    $timer.Add_Tick({ $form.BringToFront() })
                    $timer.Start()
                }
                [System.Windows.Forms.Application]::Run($form)
                """;
            process = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", script])
            {
                UseShellExecute = false, CreateNoWindow = true,
            })!;
            Eventually(() => (Window = Find()) != IntPtr.Zero, "oyun penceresi açılmadı", 60);
            Pump(500);
            Click();
            Eventually(() => GetForegroundWindow() == Window, "oyun penceresi öne alınamadı");
            output.WriteLine($"{(share < 1 ? "öbür program" : "oyun")}: {watch.Elapsed.TotalSeconds:0.0} sn'de öne alındı, her zaman üstte: {IsTopmost(Window)}");
        }

        public IntPtr Window { get; private set; }

        /// <summary>Pencerenin sol üst köşesine tıklar: çeviri kutusunun ve ortadaki pencerenin dışı.</summary>
        public void Click()
        {
            GetWindowRect(Window, out var rect);
            SetCursorPos(rect.Left + 20, rect.Top + 20);
            mouse_event(2, 0, 0, 0, 0);
            mouse_event(4, 0, 0, 0, 0);
        }

        /// <summary>Program kendini yeniden öne aldı: pencere kendi bandının (olağan ya da "her zaman üstte") en üstüne geçer.</summary>
        public void Raise() => SetWindowPos(Window, IsTopmost(Window) ? new IntPtr(-1) : IntPtr.Zero, 0, 0, 0, 0, 0x0013);

        private IntPtr Find()
        {
            for (var window = GetTopWindow(IntPtr.Zero); window != IntPtr.Zero; window = GetWindow(window, GwHwndNext))
            {
                GetWindowThreadProcessId(window, out var owner);
                if (owner != process.Id || !IsWindowVisible(window)) continue;
                GetWindowRect(window, out var rect);
                if (rect.Right - rect.Left >= GetSystemMetrics(0) * share * 0.9) return window;
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
            process.Dispose();
        }
    }

    private static bool IsTopmost(IntPtr window) => ((long)GetWindowLongPtrW(window, -20) & 8) != 0;

    private static bool IsAbove(IntPtr window, IntPtr below)
    {
        for (var next = GetWindow(window, GwHwndNext); next != IntPtr.Zero; next = GetWindow(next, GwHwndNext))
            if (next == below) return true;
        return false;
    }

    /// <summary>Ekranın verilen yerindeki (0…1; verilmezse ortası) piksel (0x00BBGGRR).</summary>
    private static uint Pixel(double x = 0.5, double y = 0.5)
    {
        var context = GetDC(IntPtr.Zero);
        try { return GetPixel(context, (int)(GetSystemMetrics(0) * x), (int)(GetSystemMetrics(1) * y)); }
        finally { _ = ReleaseDC(IntPtr.Zero, context); }
    }

    private static void Eventually(Func<bool> condition, string message, int seconds = 10) => Eventually(condition, () => message, seconds);

    private static void Eventually(Func<bool> condition, Func<string> message, int seconds = 10)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed.TotalSeconds > seconds) Assert.Fail($"{message()} (orta piksel {Pixel():X6})");
            Pump(50);
        }
    }

    /// <summary>Arayüz iş parçacığının ileti döngüsünü verilen süre çalıştırır.</summary>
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

    private static void OnStaThread(Action test)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception error) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
