// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Shell;

/// <summary>Ön plandaki pencere okunan oyun penceresine göre ne: kendisi, aynı programın başka penceresi, başka program.</summary>
public enum GameLayerForeground { Unknown, Game, Program, Other }

/// <summary>Yerinde çeviri katmanı neden görünmüyor (günlük satırı için); görünüyorsa <see cref="None"/>.</summary>
public enum GameLayerReason { None, SettingOff, NotOnComputer, NoFrame, Closed, Hidden, Minimized, OtherDesktop, Shape, Nothing }

/// <summary>
/// Oyun penceresinin üstündeki yerinde çeviri katmanının Z sırası kuralı (#1479, CS-BZR3ZC). Mac'te aynı kural
/// <c>GameLayerOrder</c> (CouchSubsCore); ortak vakalar core/Tests/CouchSubsCoreTests/Fixtures/game-layer.json.
/// <para>
/// Katman eskiden hiç "her zaman üstte" değildi, yalnız oyun penceresinin hemen üstüne konuyordu. Oyun penceresinin kendisi
/// "her zaman üstte" ise ve üstünde başka pencere yoksa katman altında kalıyordu; oyun penceresi her öne alınışında da bir
/// sonraki yoklamaya kadar katmanı örtüyordu. Artık oyun penceresi ön plandayken katman da her zaman üsttedir. Öne başka
/// bir pencere gelince bu kalkar ve katman yine oyun penceresinin hemen üstünde, öndeki pencerenin arkasında durur.
/// </para>
/// </summary>
public static class GameLayerOrder
{
    /// <summary>
    /// Aynı programın öndeki penceresi oyunun en az bu kadarını kaplıyorsa onu örtüyor sayılır (tam ekran penceresinin ince
    /// araç çubuğu sayılmaz).
    /// </summary>
    public const double CoverShare = 0.06;

    /// <summary>
    /// Katman her zaman üstte mi: oyun penceresi ya da aynı programın onu örtmeyen bir penceresi ön plandayken evet. Ön
    /// plan bilinmiyorsa (pencereler arası geçişte Windows bir an boş döner) önceki durum sürer.
    /// </summary>
    public static bool Front(GameLayerForeground foreground, bool covers, bool previous) => foreground switch
    {
        GameLayerForeground.Unknown => previous,
        GameLayerForeground.Game => true,
        GameLayerForeground.Program => !covers,
        _ => false,
    };

    /// <summary>Öbür pencere oyun penceresinin en az <see cref="CoverShare"/> kadarının üstüne geliyor mu.</summary>
    public static bool Covers(PixelRect game, PixelRect other)
    {
        if (game.Width <= 0 || game.Height <= 0) return false;
        var width = Math.Min(game.Right, other.Right) - Math.Max(game.Left, other.Left);
        var height = Math.Min(game.Bottom, other.Bottom) - Math.Max(game.Top, other.Top);
        return width > 0 && height > 0 && (double)width * height >= CoverShare * game.Width * game.Height;
    }

    /// <summary>Katmanın penceresi ile oyun penceresinin kenarları arasındaki en büyük fark (ekran ölçeğinin yuvarlaması).</summary>
    public const int PlaceTolerance = 4;

    /// <summary>Katmanın penceresi oyun penceresinin tam üstünde mi.</summary>
    public static bool InPlace(PixelRect layer, PixelRect target) =>
        Math.Abs(layer.Left - target.Left) <= PlaceTolerance && Math.Abs(layer.Top - target.Top) <= PlaceTolerance
        && Math.Abs(layer.Right - target.Right) <= PlaceTolerance && Math.Abs(layer.Bottom - target.Bottom) <= PlaceTolerance;
}

/// <summary>
/// Katmanın bir yoklamadaki durumu, günlük için. Pencere başlığı ya da program adı yazılmaz.
/// </summary>
public sealed record GameLayerState
{
    public GameLayerReason Reason { get; init; }
    public int Items { get; init; }
    public GameLayerForeground Foreground { get; init; }
    public bool GameFullScreen { get; init; }
    public bool GameTopmost { get; init; }
    public bool LayerTopmost { get; init; }
    public bool LayerAbove { get; init; }
    /// <summary>Katmanın penceresinin gerçek yeri ve olması gereken yer (piksel).</summary>
    public PixelRect? Layer { get; init; }
    public PixelRect? Target { get; init; }
    /// <summary>Katmanın penceresini Windows gizliyor (başka bir sanal masaüstünde kalmış olabilir).</summary>
    public bool LayerCloaked { get; init; }
    /// <summary>İçerik pencerenin boyunda değilse içeriğin boyu.</summary>
    public (int Width, int Height)? Content { get; init; }
    /// <summary>Okunan karenin ve pencerenin boyu; yalnız <see cref="GameLayerReason.Shape"/> için.</summary>
    public (int Width, int Height) Frame { get; init; }
    public (int Width, int Height) Window { get; init; }

    public string Line
    {
        get
        {
            const string name = "oyun penceresi katmanı: ";
            if (Reason == GameLayerReason.Nothing) return name + "gizli (çizilecek öğe yok)";
            if (Reason != GameLayerReason.None) return $"{name}kapalı ({Why})";
            var game = string.Join(", ", new[] { GameFullScreen ? "tam ekran" : null, GameTopmost ? "her zaman üstte" : null }.OfType<string>());
            return $"{name}açık, {Items} öğe; {Front}" + (game.Length > 0 ? $"; oyun penceresi {game}" : "")
                + $"; katman oyunun {(LayerAbove ? "üstünde" : "ALTINDA")}{(LayerTopmost ? ", her zaman üstte" : "")}"
                + (Layer is not { } at || Target is not { } target ? ""
                    : GameLayerOrder.InPlace(at, target) ? $"; yeri {Text(at)}" : $"; katman YERİNDE DEĞİL: {Text(at)}, hedef {Text(target)}")
                + (LayerCloaked ? "; katmanı Windows gizliyor" : "") + (Content is { } content ? $"; içeriği {content.Width}x{content.Height}" : "");
        }
    }

    /// <summary>Boy ve sol üst köşe: "1920x1080 (0,0)".</summary>
    public static string Text(PixelRect rect) => $"{rect.Width}x{rect.Height} ({rect.Left},{rect.Top})";

    private string Front => Foreground switch
    {
        GameLayerForeground.Game => "oyun penceresi ön planda",
        GameLayerForeground.Program => "programın başka penceresi ön planda",
        GameLayerForeground.Other => "başka pencere ön planda",
        _ => "ön plan bilinmiyor",
    };

    private string Why => Reason switch
    {
        GameLayerReason.SettingOff => "ayar kapalı",
        GameLayerReason.NotOnComputer => "altyazı bilgisayar ekranında değil",
        GameLayerReason.NoFrame => "pencereden kare gelmedi",
        GameLayerReason.Closed => "pencere kapandı",
        GameLayerReason.Hidden => "pencere görünmüyor",
        GameLayerReason.Minimized => "pencere küçültülmüş",
        GameLayerReason.OtherDesktop => "pencere başka masaüstünde",
        _ => $"kare oranı uymuyor: kare {Frame.Width}x{Frame.Height}, pencere {Window.Width}x{Window.Height}",
    };
}

/// <summary>
/// Katmanın durumunu günlüğe seyrelterek verir: yalnız değişince (öğe sayısının değişmesi sayılmaz) ve en çok
/// <see cref="MinIntervalMs"/> arayla. Arada değişen durum, süre dolunca hâlâ farklıysa yazılır.
/// </summary>
public sealed class GameLayerLog
{
    public const long MinIntervalMs = 5000;

    private GameLayerState? last;
    private long lastAt;

    /// <summary>Yazılacak satır; yazılmayacaksa null.</summary>
    public string? Next(GameLayerState state, long now)
    {
        var key = state with { Items = 0 };
        if (key == last || (last is not null && now - lastAt < MinIntervalMs)) return null;
        last = key;
        lastAt = now;
        return state.Line;
    }

    /// <summary>Yeni oturum: ilk durum yeniden yazılır.</summary>
    public void Reset() => last = null;
}
