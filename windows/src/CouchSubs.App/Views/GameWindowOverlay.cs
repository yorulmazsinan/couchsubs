// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CouchSubs.App.Services;
using CouchSubs.Core;
using CouchSubs.Shell;

namespace CouchSubs.App.Views;

/// <summary>
/// Okunan oyun penceresinin (chiaki-ng, PS Remote Play, seçilen pencere) tam üstünde, kenarsız, tıklamaları geçiren saydam
/// katman (#1479, #1616; Mac GameWindowOverlayController). Telefon balonları, harita kartı ve ek alanların çevirileri burada
/// kendi yerlerinde çizilir (yayın penceresindeki <see cref="PhoneBlocksCanvas"/> ve <see cref="ScreenTextCanvas"/>); altyazı
/// satırları altyazı penceresinde kalır.
/// <para>
/// Pencerenin yeri saniyede 10 kez yoklanır (<see cref="GameWindowPlacement.TrackInterval"/>): taşınınca, boyu değişince,
/// başka ekrana geçince katman da gider. Oyun penceresi ön plandayken katman her zaman üsttedir (altyazı penceresinin
/// altında), öne başka bir pencere gelince oyun penceresinin hemen üstüne iner ve öndeki pencerenin arkasında kalır
/// (<see cref="GameLayerOrder"/>, CS-BZR3ZC). Pencere simge durumuna küçültülür, başka bir masaüstüne geçer ya da kapanırsa
/// katman gizlenir ve öğeler eskisi gibi altyazı penceresinde gösterilir (<see cref="AreaChanged"/>). Yakalama yalnız oyun
/// penceresini okuduğu için bu katman okunmaz.
/// </para>
/// <para>
/// Uygulama sistem DPI'ı ile çalışır; ölçü ve yerleştirme anlık olarak ekran başına DPI bağlamında (piksel) yapılır, katman
/// her ekranda pencereyle birebir çakışır. Bağlam desteklenmiyorsa (eski Windows 10) sistem birimleriyle sürer.
/// </para>
/// </summary>
internal sealed partial class GameWindowOverlay : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x20;
    private const long WsExToolWindow = 0x80;
    private const long WsExTopmost = 0x8;
    private const long WsExNoActivate = 0x08000000;
    private const uint GwHwndPrev = 3;
    private const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoActivate = 0x0010, SwpNoOwnerZOrder = 0x0200;
    private const uint GaRootOwner = 3;
    private const uint MonitorDefaultToNearest = 2;
    /// <summary>Z sırasında yukarı doğru en çok bu kadar pencereye bakılır (sıra o sırada değişirse döngü sürmesin).</summary>
    private const int MaxWindowsAbove = 2000;
    private static readonly IntPtr HwndTop = IntPtr.Zero;
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNoTopmost = new(-2);
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);
    private const int DwmwaExtendedFrameBounds = 9, DwmwaCloaked = 14;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial IntPtr GetWindowLongPtr(IntPtr window, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(IntPtr window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr window, out NativeRect rect);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetWindow(IntPtr window, uint command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetAncestor(IntPtr window, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor; public NativeRect Work; public uint Flags; }

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect value, int size);

    [LibraryImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static partial int DwmGetWindowAttributeInt(IntPtr window, int attribute, out int value, int size);

    private readonly PhoneBlocksCanvas phoneLayer = new();
    private readonly ScreenTextCanvas screenTextLayer = new();
    private readonly DispatcherTimer tracker = new() { Interval = GameWindowPlacement.TrackInterval };
    private IntPtr handle;
    private IntPtr source;
    private int items;
    /// <summary>Oyun penceresi ön planda: katman her zaman üstte (<see cref="GameLayerOrder.Front"/>).</summary>
    private bool front;
    private readonly GameLayerLog log = new();
    /// <summary>Son yoklamadaki durum (testler için).</summary>
    internal GameLayerState? Status { get; private set; }
    /// <summary>"Katman yerinde değil" satırı en son ne zaman yazıldı (en çok yarım dakikada bir).</summary>
    private long misplacedAt = -MisplacedLogMs;
    private const long MisplacedLogMs = 30_000;
    /// <summary>Ekran başına DPI bağlamı bu Windows'ta yok: bir daha denenmez.</summary>
    private static bool noDpiContext;

    /// <summary>Okunan pencerenin ekrandaki yeri (piksel); izlenmiyorsa ya da görünmüyorsa null.</summary>
    public PixelRect? Area { get; private set; }

    /// <summary>Katman kullanılabilir oldu ya da artık kullanılamıyor: altyazı penceresi öğeleri yeniden dağıtır.</summary>
    public event Action? AreaChanged;

    /// <summary>Katman her zaman üstte olanların en üstüne kondu: altyazı penceresi yeniden onun üstüne alınır.</summary>
    public event Action? Raised;

    /// <summary>"Ekranı Karart" açık: siyah pencere katmanın üstünde kalsın diye katman her zaman üstte olmaz.</summary>
    public Func<bool> ScreenDimmed { get; init; } = () => false;

    public GameWindowOverlay()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Title = "CouchSubs";
        Left = -32000;
        Top = -32000;
        Width = 16;
        Height = 9;
        UseLayoutRounding = true;
        Content = new Grid { Children = { phoneLayer, screenTextLayer } };
        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            var style = (long)GetWindowLongPtr(handle, GwlExStyle);
            // Fare alttaki oyun penceresine geçer, odak alınmaz, Alt+Tab listesinde görünmez.
            SetWindowLongPtr(handle, GwlExStyle, (IntPtr)(style | WsExTransparent | WsExNoActivate | WsExToolWindow));
        };
        tracker.Tick += (_, _) => Track();
    }

    /// <summary>Yoklama açık mı (<see cref="GameWindowPlacement.Applies"/>). Kapanınca katman gizlenir; olay bildirilmez.</summary>
    public void Follow(bool on)
    {
        if (detached) on = false;
        if (on)
        {
            if (tracker.IsEnabled) return;
            tracker.Start();
            // İlk yoklama hemen ama çağıranın (altyazı penceresinin çizimi) içinde değil: bildirim onu yeniden çağırır.
            Dispatcher.BeginInvoke(() => { if (tracker.IsEnabled) Track(); }, DispatcherPriority.Background);
            return;
        }
        tracker.Stop();
        Area = null;
        source = IntPtr.Zero;
        if (IsVisible) Hide();
    }

    /// <summary>Çizilecek öğeler: telefon (sohbet paneli ya da balonlar) ve kendi yerinde çizilen ekran yazıları.</summary>
    /// <param name="subtitles">Altyazı satırlarının ekrandaki yeri (WPF birimi); ekran yazısı kutusu onunla çakışmaz.</param>
    /// <param name="square">"Köşe: Köşeli" (#1613): ekran yazısı kutularının bizim yuvarlak köşesi kalkar.</param>
    public void Show(IReadOnlyList<ScreenTranslation.Item>? phone, IReadOnlyList<ScreenTranslation.Item> inPlace, Rect? subtitles, bool square = false)
    {
        items = (phone?.Count ?? 0) + inPlace.Count;
        phoneLayer.Show(phone);
        Rect? avoiding = null;
        if (subtitles is { } s && IsVisible && PresentationSource.FromVisual(this) is not null)
        {
            var topLeft = PointFromScreen(new Point(s.Left, s.Top));
            var bottomRight = PointFromScreen(new Point(s.Right, s.Bottom));
            avoiding = new Rect(topLeft, bottomRight);
        }
        screenTextLayer.Show(inPlace, avoiding, square);
        Present();
    }

    /// <summary>Katmanı yalnız oyun penceresi görünürken ve çizilecek bir şey varken gösterir.</summary>
    private void Present()
    {
        var wanted = Area is not null && items > 0;
        if (wanted && !IsVisible)
        {
            Show();
            Place(Area!.Value);
        }
        else if (!wanted && IsVisible) Hide();
    }

    private bool detached;

    public void Detach()
    {
        if (detached) return;
        detached = true;
        tracker.Stop();
        try { Close(); }
        catch (InvalidOperationException error) { StartupGuard.Log("Oyun penceresi katmanı kapatılamadı", error); }
    }

    /// <summary>Okunan pencerenin yerini yoklar; değiştiyse katmanı taşır ve bildirir, Z sırasını oyun penceresinin üstünde tutar.</summary>
    private void Track()
    {
        PixelRect? area;
        GameLayerState state;
        var content = ContentSize();
        var dpi = EnterPixels();
        try
        {
            var info = CapturedWindow.Current;
            source = info?.Window ?? IntPtr.Zero;
            var probe = info is null ? (GameWindowProbe?)null : Probe(info);
            area = probe is { } known ? GameWindowPlacement.Area(known) : null;
            var foreground = Foreground(area, out var covers);
            front = !ScreenDimmed() && GameLayerOrder.Front(foreground, covers, front);
            if (area is { } moved && IsVisible)
            {
                if (Area == area && InPlace(moved)) KeepAbove();
                else Place(moved);
            }
            Status = state = State(probe, foreground, content);
        }
        finally { LeavePixels(dpi); }
        // Bu yoklamada açılacak katmanın durumu bir sonrakinde yazılır (daha yerleşmedi).
        if (area == Area && log.Next(state, Environment.TickCount64) is { } line) SubtitleLog.Write(line);
        if (area == Area) return;
        Area = area;
        Present();
        AreaChanged?.Invoke();
    }

    /// <summary>
    /// Kayıtlı yeri olmayan altyazı penceresinin ekranı (<see cref="OverlayPlacement.ChooseScreen"/>, #1909). Okunan pencere ve
    /// ekranlar aynı DPI bağlamında, pikselle ölçülür: farklı ölçekli monitörlerde de doğru ekran seçilir. Bu katmanın
    /// açık olmasına (ayarına) bağlı değildir.
    /// </summary>
    internal static OverlayScreenChoice ChooseScreen(bool saved, bool readsWindow, OverlayScreenChoice previous)
    {
        if (saved || !readsWindow) return OverlayPlacement.ChooseScreen(saved, readsWindow, null, [], previous);
        var dpi = EnterPixels();
        try
        {
            var window = CapturedWindow.Current is { } info && GameWindowPlacement.OnScreen(Probe(info)) is { } rect
                ? new ScreenArea(rect.Left, rect.Top, rect.Width, rect.Height) : (ScreenArea?)null;
            return OverlayPlacement.ChooseScreen(saved, readsWindow, window, Displays.InPixels(), previous);
        }
        finally { LeavePixels(dpi); }
    }

    private static GameWindowProbe Probe(CapturedWindow.Info info)
    {
        var window = info.Window;
        if (!IsWindow(window)) return new GameWindowProbe(false, false, false, false, null, null, info.FrameWidth, info.FrameHeight);
        PixelRect? visual = DwmGetWindowAttribute(window, DwmwaExtendedFrameBounds, out var bounds, Marshal.SizeOf<NativeRect>()) == 0
            ? new PixelRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom) : null;
        var rect = Bounds(window);
        var cloaked = DwmGetWindowAttributeInt(window, DwmwaCloaked, out var cloak, sizeof(int)) == 0 && cloak != 0;
        return new GameWindowProbe(true, IsWindowVisible(window), IsIconic(window), cloaked, visual, rect, info.FrameWidth, info.FrameHeight);
    }

    /// <summary>
    /// Katmanın penceresi gerçekten oyun penceresinin üstünde mi: yer yalnız oyun penceresi taşınınca veriliyordu, WPF ya da
    /// Windows katmanı başka yere/boya koyarsa çeviriler görünmeden kalırdı. Değilse çağıran yeniden yerleştirir.
    /// </summary>
    private bool InPlace(PixelRect target)
    {
        if (Bounds(handle) is not { } at || GameLayerOrder.InPlace(at, target)) return true;
        if (Environment.TickCount64 - misplacedAt >= MisplacedLogMs)
        {
            misplacedAt = Environment.TickCount64;
            SubtitleLog.Write($"oyun penceresi katmanı yerinde değil: {GameLayerState.Text(at)}, hedef {GameLayerState.Text(target)}; yeniden yerleştiriliyor");
        }
        return false;
    }

    private static PixelRect? Bounds(IntPtr window) =>
        GetWindowRect(window, out var r) ? new PixelRect(r.Left, r.Top, r.Right, r.Bottom) : null;

    /// <summary>İçerik pencerenin boyunda değilse içeriğin boyu (sistem birimiyle piksel); aynıysa null.</summary>
    private (int Width, int Height)? ContentSize()
    {
        if (!IsVisible || Bounds(handle) is not { } window || Content is not FrameworkElement content) return null;
        var dpi = VisualTreeHelper.GetDpi(this);
        var (width, height) = ((int)Math.Round(content.ActualWidth * dpi.DpiScaleX), (int)Math.Round(content.ActualHeight * dpi.DpiScaleY));
        return Math.Abs(width - window.Width) <= GameLayerOrder.PlaceTolerance && Math.Abs(height - window.Height) <= GameLayerOrder.PlaceTolerance
            ? null : (width, height);
    }

    /// <summary>
    /// Katman bu oturumda hiç kullanılmıyor (ayar kapalı ya da altyazı bu bilgisayarda değil): nedeni günlüğe bir kez.
    /// </summary>
    public void NotUsed(GameLayerReason reason)
    {
        if (log.Next(new GameLayerState { Reason = reason }, Environment.TickCount64) is { } line) SubtitleLog.Write(line);
    }

    /// <summary>Çeviri durdu: sonraki oturumun ilk durumu yeniden yazılır.</summary>
    public void ResetLog() => log.Reset();

    /// <summary>Katmanı pencerenin üstüne (piksel) taşır ve Z sırasındaki yerine koyar.</summary>
    private void Place(PixelRect area)
    {
        if (handle == IntPtr.Zero) return;
        var dpi = EnterPixels();
        try
        {
            SetWindowPos(handle, InsertAfter(), area.Left, area.Top, Math.Max(1, area.Width), Math.Max(1, area.Height),
                SwpNoActivate | SwpNoOwnerZOrder);
        }
        finally { LeavePixels(dpi); }
        if (front) Raised?.Invoke();
    }

    /// <summary>
    /// Katman Z sırasındaki yerinden kaydıysa düzeltir: oyun penceresi öndeyken her zaman üstte ve oyunun üstünde, değilken
    /// oyun penceresinin hemen üstünde.
    /// </summary>
    private void KeepAbove()
    {
        if (handle == IntPtr.Zero || source == IntPtr.Zero) return;
        var topmost = IsTopmost(handle);
        if (front ? topmost && IsAbove() : GetWindow(source, GwHwndPrev) == handle && (!topmost || IsTopmost(source))) return;
        SetWindowPos(handle, InsertAfter(), 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
        if (front) Raised?.Invoke();
    }

    /// <summary>
    /// Z sırasında katmanın konacağı yer. Oyun penceresi öndeyken her zaman üstte olanların en üstü. Değilken oyun
    /// penceresinin hemen üstündeki pencerenin arkası (yani oyun penceresinin hemen önü); üstünde pencere yoksa en ön. Oyun
    /// penceresinin kendisi "her zaman üstte" ise en ön de "her zaman üstte" olmalıdır, yoksa katman onun altında kalır.
    /// </summary>
    private IntPtr InsertAfter()
    {
        if (front) return HwndTopmost;
        if (source == IntPtr.Zero) return HwndTop;
        var sourceTopmost = IsTopmost(source);
        var above = Above();
        // Her zaman üstte olmayan bir pencerenin arkasına konunca katmanın "her zaman üstte"si kendiliğinden kalkar; üstteki
        // öyle değilse önce kaldırılır (katman o an oyun penceresinin hemen üstüne iner).
        if (IsTopmost(handle) && !sourceTopmost && (above == IntPtr.Zero || IsTopmost(above)))
        {
            SetWindowPos(handle, HwndNoTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
            above = Above();
        }
        return above != IntPtr.Zero ? above : sourceTopmost ? HwndTopmost : HwndTop;
    }

    /// <summary>Oyun penceresinin hemen üstündeki pencere (katmanın kendisi sayılmaz); yoksa sıfır.</summary>
    private IntPtr Above()
    {
        var above = GetWindow(source, GwHwndPrev);
        return above == handle ? GetWindow(handle, GwHwndPrev) : above;
    }

    private static bool IsTopmost(IntPtr window) => ((long)GetWindowLongPtr(window, GwlExStyle) & WsExTopmost) != 0;

    /// <summary>Katman Z sırasında oyun penceresinin üstünde mi (arada başka pencere olabilir).</summary>
    private bool IsAbove()
    {
        var window = GetWindow(source, GwHwndPrev);
        for (var i = 0; window != IntPtr.Zero && i < MaxWindowsAbove; i++, window = GetWindow(window, GwHwndPrev))
            if (window == handle) return true;
        return false;
    }

    /// <summary>Ön plandaki pencere oyun penceresi mi, aynı programın başka penceresi mi (oyunu örtüyor mu), başka program mı.</summary>
    private GameLayerForeground Foreground(PixelRect? area, out bool covers)
    {
        covers = false;
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || source == IntPtr.Zero) return GameLayerForeground.Unknown;
        if (window == source) return GameLayerForeground.Game;
        GetWindowThreadProcessId(window, out var process);
        GetWindowThreadProcessId(source, out var game);
        if ((process == 0 || process != game) && GetAncestor(window, GaRootOwner) != source) return GameLayerForeground.Other;
        covers = area is { } rect && Bounds(window) is { } other && GameLayerOrder.Covers(rect, other);
        return GameLayerForeground.Program;
    }

    private GameLayerState State(GameWindowProbe? known, GameLayerForeground foreground, (int Width, int Height)? content)
    {
        if (known is not { } probe) return new GameLayerState { Reason = GameLayerReason.NoFrame };
        var reason = GameWindowPlacement.Reason(probe);
        if (reason != GameLayerReason.None)
        {
            var rect = probe.Window ?? probe.Visual ?? default;
            return reason == GameLayerReason.Shape
                ? new GameLayerState { Reason = reason, Frame = (probe.FrameWidth, probe.FrameHeight), Window = (rect.Width, rect.Height) }
                : new GameLayerState { Reason = reason };
        }
        if (!IsVisible || handle == IntPtr.Zero) return new GameLayerState { Reason = GameLayerReason.Nothing };
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var full = GetMonitorInfo(MonitorFromWindow(source, MonitorDefaultToNearest), ref info) && probe.Window is { } w
            && w.Left <= info.Monitor.Left && w.Top <= info.Monitor.Top && w.Right >= info.Monitor.Right && w.Bottom >= info.Monitor.Bottom;
        return new GameLayerState
        {
            Items = items, Foreground = foreground, GameFullScreen = full, GameTopmost = IsTopmost(source),
            LayerTopmost = IsTopmost(handle), LayerAbove = IsAbove(), Layer = Bounds(handle), Target = GameWindowPlacement.Area(probe),
            LayerCloaked = DwmGetWindowAttributeInt(handle, DwmwaCloaked, out var cloak, sizeof(int)) == 0 && cloak != 0,
            Content = content,
        };
    }

    /// <summary>Bu iş parçacığını geçici olarak ekran başına DPI bağlamına alır (ölçüler piksel); eski bağlamı döner.</summary>
    private static IntPtr EnterPixels()
    {
        if (noDpiContext) return IntPtr.Zero;
        try { return SetThreadDpiAwarenessContext(PerMonitorAwareV2); }
        catch (EntryPointNotFoundException)
        {
            noDpiContext = true;
            return IntPtr.Zero;
        }
    }

    private static void LeavePixels(IntPtr previous)
    {
        if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
    }
}
