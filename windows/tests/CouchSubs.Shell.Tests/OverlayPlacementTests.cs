// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Shell.Tests;

/// <summary>Bilgisayar ekranındaki altyazı penceresinin yeri: bozuk ya da eski kayıt pencereyi ekran dışına ya da sıfır boya koymaz.</summary>
public class OverlayPlacementTests
{
    /// <summary>1920×1080 tek ekran, altta 48 birimlik görev çubuğu.</summary>
    private static readonly ScreenArea Screen = new(0, 0, 1920, 1080);
    private static readonly ScreenArea Work = new(0, 0, 1920, 1032);
    private const double Height = 500;

    private static void AssertDefault(OverlayBounds placed)
    {
        Assert.Equal(1344, placed.Width);
        Assert.Equal((1920 - 1344) / 2.0, placed.Left);
        Assert.Equal(1032 - 1032 * 0.04 - Height, placed.Top, 6);
    }

    /// <summary>"Yazı kadar" kutu oyundaki altyazının ekrandaki boyu kadar, her yana 8 piksel (1080p'ye göre) pay.</summary>
    [Fact]
    public void CoverSizeIsTheSubtitleOnScreenPlusMargin()
    {
        var box = new CouchSubs.Core.TextBox(0.25, 0.75, 0.75, 0.875);
        var full = OverlayPlacement.CoverSize(box, 1920, 1080, 1);
        Assert.NotNull(full);
        Assert.Equal(976.0, full.Value.Width);
        Assert.Equal(151.0, full.Value.Height);
        // 4K'da (ölçek 2) pay da iki katı.
        var large = OverlayPlacement.CoverSize(box, 3840, 2160, 2);
        Assert.NotNull(large);
        Assert.Equal(1952.0, large.Value.Width);
        Assert.Equal(302.0, large.Value.Height);
    }

    /// <summary>"Örtsün"ün güncel satırı her koyulukta tam opak (X, MertTurna19); öbür yerleşimlerde ve önceki satırda koyuluk geçerli.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(72)]
    [InlineData(100)]
    public void CoverBoxIsOpaqueAtEveryDarkness(int background)
    {
        Assert.Equal(1.0, OverlayPlacement.BoxOpacity(background, covering: true, current: true));
        Assert.Equal(background / 100.0, OverlayPlacement.BoxOpacity(background, covering: false, current: true), 9);
        Assert.Equal(background / 100.0 * 0.83, OverlayPlacement.BoxOpacity(background, covering: true, current: false), 9);
    }

    /// <summary>"Zeminsiz" (koyuluk 0) "Örtsün"de de zemin çizmez (X, beta.105: saydam seçen kullanıcı gri kutu görüyordu).</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void NoBackgroundIsTransparentInEveryPlacement(bool covering, bool current)
    {
        Assert.Equal(0.0, OverlayPlacement.BoxOpacity(0, covering, current));
        Assert.Equal(0.0, OverlayPlacement.BoxOpacity(-5, covering, current));
    }

    /// <summary>
    /// Ortak vakalar core/Tests/CouchSubsCoreTests/Fixtures/box-opacity.json (Mac OverlayCoverTests, Android OverlayCoverTest
    /// aynı): kutunun opaklığı ve ayar ekranındaki "Koyuluk" notu. İki kullanıcı (X ve Google Play, beta.107) "zemin koyuluğu
    /// ayarlanamıyor" dedi: "Örtsün"de en yeni satır her koyulukta opak kalır (İngilizce görünmesin), not bunu söyler.
    /// </summary>
    [Fact]
    public void SharedBoxOpacityCases()
    {
        var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(FixtureDirectory(), "box-opacity.json"));
        using var fixture = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var cases = fixture.RootElement.GetProperty("opacity").EnumerateArray().ToList();
        Assert.NotEmpty(cases);
        foreach (var item in cases)
        {
            var actual = OverlayPlacement.BoxOpacity(item.GetProperty("background").GetInt32(), item.GetProperty("covering").GetBoolean(),
                item.GetProperty("current").GetBoolean());
            Assert.True(Math.Abs(actual - item.GetProperty("opacity").GetDouble()) < 1e-9, item.ToString());
        }
        foreach (var item in fixture.RootElement.GetProperty("note").EnumerateArray())
        {
            var placement = Enum.Parse<CouchSubs.Core.SubtitlePlacement>(item.GetProperty("placement").GetString()!, ignoreCase: true);
            Assert.True(OverlayPlacement.DarknessFixedByCover(placement, item.GetProperty("background").GetInt32()) == item.GetProperty("shown").GetBoolean(),
                item.ToString());
        }
    }

    /// <summary>
    /// Ortak vakalar core/Tests/CouchSubsCoreTests/Fixtures/tight-cover.json (Mac OverlayCoverTests, Android OverlayCoverTest
    /// aynı): "Sıkı örtü" varsayılan ve eski kayıtta kapalı, kaydedilip geri okunur, anahtar yalnız "Örtsün"de görünür.
    /// </summary>
    [Fact]
    public void SharedTightCoverCases()
    {
        var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(FixtureDirectory(), "tight-cover.json"));
        using var fixture = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        Assert.False(new CouchSubs.Core.SubtitleStyle().TightCover);
        var stored = fixture.RootElement.GetProperty("stored").EnumerateArray().ToList();
        Assert.NotEmpty(stored);
        foreach (var item in stored)
        {
            // Windows kaydı PascalCase; değerler aynı.
            var style = item.GetProperty("style");
            var tight = style.TryGetProperty("tightCover", out var value) && value.GetBoolean();
            var json = tight || style.TryGetProperty("tightCover", out _)
                ? "{\"FontSize\":46,\"TightCover\":" + (tight ? "true" : "false") + "}" : "{\"FontSize\":46}";
            var loaded = System.Text.Json.JsonSerializer.Deserialize<CouchSubs.Core.SubtitleStyle>(json)!;
            Assert.Equal(item.GetProperty("tightCover").GetBoolean(), loaded.TightCover);
            var again = System.Text.Json.JsonSerializer.Deserialize<CouchSubs.Core.SubtitleStyle>(System.Text.Json.JsonSerializer.Serialize(loaded))!;
            Assert.Equal(loaded.TightCover, again.TightCover);
        }
        foreach (var item in fixture.RootElement.GetProperty("shown").EnumerateArray())
        {
            var placement = Enum.Parse<CouchSubs.Core.SubtitlePlacement>(item.GetProperty("placement").GetString()!, ignoreCase: true);
            Assert.Equal(item.GetProperty("shown").GetBoolean(), OverlayPlacement.TightCoverShown(placement));
        }
    }

    private static string FixtureDirectory([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source)!, "..", "..", "..", "core", "Tests", "CouchSubsCoreTests", "Fixtures");

    /// <summary>Kutu yoksa, boşsa ya da altyazı olamayacak kadar yüksekse kutu eskisi gibi yazı kadar kalır.</summary>
    [Theory]
    [InlineData(0.4, 0.8, 0.4, 0.9)]
    [InlineData(0.2, 0.1, 0.8, 0.9)]
    public void CoverSizeIgnoresBoxesThatAreNotASubtitle(double left, double top, double right, double bottom)
    {
        Assert.Null(OverlayPlacement.CoverSize(new CouchSubs.Core.TextBox(left, top, right, bottom), 1920, 1080, 1));
        Assert.Null(OverlayPlacement.CoverSize(null, 1920, 1080, 1));
    }

    [Fact]
    public void NothingSavedOpensAtBottomCenter() => AssertDefault(OverlayPlacement.Place(null, Screen, Work, Height));

    [Fact]
    public void SavedPlaceOnScreenIsKept()
    {
        var placed = OverlayPlacement.Place(new OverlayBounds(100, 400, 1000), Screen, Work, Height);
        Assert.Equal(new OverlayBounds(100, 400, 1000), placed);
    }

    [Theory]
    [InlineData(double.NaN, 400, 1000)]
    [InlineData(100, double.PositiveInfinity, 1000)]
    [InlineData(100, 400, 0)]
    [InlineData(100, 400, -50)]
    [InlineData(100, 400, double.NaN)]
    public void BrokenSaveFallsBackToDefault(double left, double top, double width) =>
        AssertDefault(OverlayPlacement.Place(new OverlayBounds(left, top, width), Screen, Work, Height));

    /// <summary>Sağdaki ikinci ekran çıkarıldı: kayıtlı yer artık hiçbir ekranda değil.</summary>
    [Theory]
    [InlineData(2100, 400)]
    [InlineData(-3000, 400)]
    [InlineData(100, 1060)]
    [InlineData(100, -480)]
    public void OffScreenSaveFallsBackToDefault(double left, double top) =>
        AssertDefault(OverlayPlacement.Place(new OverlayBounds(left, top, 1000), Screen, Work, Height));

    [Fact]
    public void SecondScreenOnTheLeftIsKept()
    {
        var both = new ScreenArea(-1920, 0, 3840, 1080);
        var placed = OverlayPlacement.Place(new OverlayBounds(-1600, 500, 1200), both, Work, Height);
        Assert.Equal(new OverlayBounds(-1600, 500, 1200), placed);
    }

    [Fact]
    public void WidthIsClampedToScreens()
    {
        Assert.Equal(1920, OverlayPlacement.Place(new OverlayBounds(0, 400, 99999), Screen, Work, Height).Width);
        Assert.Equal(OverlayPlacement.SmallestWidth, OverlayPlacement.Place(new OverlayBounds(0, 400, 10), Screen, Work, Height).Width);
    }

    /// <summary>Ekran bilgisi okunamadıysa (sıfır ya da NaN) pencere yine geçerli bir yerde ve boyda açılır.</summary>
    [Fact]
    public void UnreadableScreensStillGiveAValidPlace()
    {
        var empty = new ScreenArea(0, 0, 0, 0);
        var broken = new ScreenArea(double.NaN, 0, double.NaN, 1080);
        foreach (var placed in new[]
                 {
                     OverlayPlacement.Place(null, empty, empty, Height),
                     OverlayPlacement.Place(new OverlayBounds(100, 100, 800), broken, broken, double.NaN),
                     OverlayPlacement.Place(null, Screen, empty, 0),
                 })
        {
            Assert.True(double.IsFinite(placed.Left) && double.IsFinite(placed.Top) && double.IsFinite(placed.Width));
            Assert.True(placed.Width >= OverlayPlacement.SmallestWidth);
        }
    }

    [Fact]
    public void ClampWidthNeverThrows()
    {
        // Math.Clamp(x, 320, 200) hata verirdi (ekranlar dar okunduysa).
        Assert.Equal(OverlayPlacement.SmallestWidth, OverlayPlacement.ClampWidth(1000, 200));
        Assert.Equal(OverlayPlacement.SmallestWidth, OverlayPlacement.ClampWidth(double.NaN, 1920));
        Assert.Equal(1920, OverlayPlacement.ClampWidth(5000, 1920));
        Assert.Equal(900, OverlayPlacement.ClampWidth(900, double.NaN));
    }

    [Fact]
    public void NonFiniteBoundsAreNotSaved()
    {
        Assert.Null(OverlayPlacement.ToSave(double.NaN, 10, 800));
        Assert.Null(OverlayPlacement.ToSave(10, double.NegativeInfinity, 800));
        Assert.Null(OverlayPlacement.ToSave(10, 10, 0));
        Assert.Equal(new OverlayBounds(10, 21, 800), OverlayPlacement.ToSave(10.2, 20.6, 799.7));
    }

    /// <summary>İki ekran: solda ana (1920×1080), sağda ikinci (2560×1440) ekran.</summary>
    private static readonly DisplayArea Main = new(@"\\.\DISPLAY1", new ScreenArea(0, 0, 1920, 1080));
    private static readonly DisplayArea Second = new(@"\\.\DISPLAY2", new ScreenArea(1920, 0, 2560, 1440));
    private static readonly ScreenArea Both = new(0, 0, 4480, 1440);

    /// <summary>"Altyazıyı konumlandır" ikinci ekranda kaydedilir: ekranın adı, o ekrana göre yer ve yükseklik oranı.</summary>
    [Fact]
    public void SaveRemembersTheScreenAndHeight()
    {
        var saved = OverlayPlacement.ToSave(2120.4, 900.2, 1400, 750, 500, [Main, Second])!;
        Assert.Equal(@"\\.\DISPLAY2", saved.Screen);
        Assert.Equal(200, saved.ScreenLeft);
        Assert.Equal(900, saved.ScreenTop);
        Assert.Equal(1.5, saved.HeightScale);
        Assert.Equal(2120, saved.Left);
    }

    /// <summary>Ekranların dizilişi değişti (ikinci ekran artık solda): pencere yine ikinci ekranda, aynı yerinde açılır.</summary>
    [Fact]
    public void SavedScreenIsFollowedWhenScreensAreRearranged()
    {
        var saved = OverlayPlacement.ToSave(2120, 900, 1400, 500, 500, [Main, Second])!;
        var moved = new DisplayArea(@"\\.\DISPLAY2", new ScreenArea(-2560, 0, 2560, 1440));
        var placed = OverlayPlacement.Place(saved, new ScreenArea(-2560, 0, 4480, 1440), Work, Height, [Main, moved]);
        Assert.Equal(-2560 + 200, placed.Left);
        Assert.Equal(900, placed.Top);
        Assert.Equal(1400, placed.Width);
    }

    /// <summary>Kayıtlı ekran çıkarıldı: tüm ekranlardaki yeri de görünmüyorsa ana ekranda varsayılan yer.</summary>
    [Fact]
    public void MissingSavedScreenFallsBack()
    {
        var saved = OverlayPlacement.ToSave(2120, 900, 1400, 500, 500, [Main, Second])!;
        AssertDefault(OverlayPlacement.Place(saved, Screen, Work, Height, [Main]));
        // Ekran listesi okunamadıysa (eski davranış) tüm ekranlardaki yer kullanılır.
        Assert.Equal(2120, OverlayPlacement.Place(saved, Both, Work, Height, []).Left);
    }

    /// <summary>Yazı boyu pencerenin durduğu ekrana göre: 1080p ana ekranın yanındaki 4K ekranda altyazı yarı boyda kalıyordu.</summary>
    [Fact]
    public void ScaleFollowsTheScreenTheWindowIsOn()
    {
        var large = new DisplayArea(@"\\.\DISPLAY2", new ScreenArea(1920, 0, 3840, 2160));
        var all = new ScreenArea(0, 0, 5760, 2160);
        var saved = OverlayPlacement.ToSave(2400, 1300, 2000, 800, 800, [Main, large])!;
        var placed = OverlayPlacement.PlaceOnScreen(saved, all, Work, Main.Area, 46, [Main, large]);
        Assert.Equal(large.Area, placed.Screen);
        Assert.Equal((2400, 1300), (placed.Bounds.Left, placed.Bounds.Top));
        // Kayıt yoksa ana ekran.
        Assert.Equal(Main.Area, OverlayPlacement.PlaceOnScreen(null, all, Work, Main.Area, 46, [Main, large]).Screen);
        // Ekran adı taşımayan eski kayıt da üstünde durduğu ekranı kullanır.
        Assert.Equal(large.Area, OverlayPlacement.PlaceOnScreen(new OverlayBounds(2400, 1300, 2000), all, Work, Main.Area, 46, [Main, large]).Screen);
    }

    private static ScreenArea Rect(System.Text.Json.JsonElement item)
    {
        var values = item.EnumerateArray().Select(v => v.GetDouble()).ToArray();
        return new ScreenArea(values[0], values[1], values[2], values[3]);
    }

    private static List<DisplayArea> FixtureDisplays(System.Text.Json.JsonElement item) =>
        [.. item.EnumerateArray().Select(d => new DisplayArea(d.GetProperty("id").GetInt32().ToString(), Rect(d.GetProperty("area"))))];

    /// <summary>
    /// Ortak vakalar core/Tests/CouchSubsCoreTests/Fixtures/overlay-screen.json (Mac OverlayScreenChoiceTests aynı): kayıtlı yer
    /// yokken altyazı penceresi okunan oyun penceresinin ekranında açılır (#1909), günlük satırı pencere adı taşımaz.
    /// </summary>
    [Fact]
    public void SharedOverlayScreenCases()
    {
        var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(FixtureDirectory(), "overlay-screen.json"));
        using var fixture = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var sequences = fixture.RootElement.GetProperty("sequences").EnumerateArray().ToList();
        Assert.NotEmpty(sequences);
        foreach (var sequence in sequences)
        {
            var name = sequence.GetProperty("name").GetString();
            var connected = FixtureDisplays(sequence.GetProperty("displays"));
            var choice = default(OverlayScreenChoice);
            Assert.Equal(OverlayScreenReason.Primary, choice.Reason);
            var index = 0;
            foreach (var step in sequence.GetProperty("steps").EnumerateArray())
            {
                var displays = step.TryGetProperty("displays", out var changed) ? FixtureDisplays(changed) : connected;
                var window = step.GetProperty("window");
                choice = OverlayPlacement.ChooseScreen(step.GetProperty("saved").GetBoolean(), step.GetProperty("reads").GetBoolean(),
                    window.ValueKind == System.Text.Json.JsonValueKind.Null ? null : Rect(window), displays, choice);
                var expected = new OverlayScreenChoice(Enum.Parse<OverlayScreenReason>(step.GetProperty("reason").GetString()!, ignoreCase: true),
                    step.TryGetProperty("display", out var display) ? display.GetInt32().ToString() : null);
                Assert.True(expected == choice, $"{name}, adım {index}: {choice}");
                index++;
            }
        }
        foreach (var item in fixture.RootElement.GetProperty("defaultPlaces").EnumerateArray())
        {
            var work = Rect(item.GetProperty("work"));
            var height = item.GetProperty("height").GetDouble();
            var placed = OverlayPlacement.Place(null, work, work, height);
            Assert.Equal(item.GetProperty("left").GetDouble(), placed.Left, 6);
            Assert.Equal(item.GetProperty("width").GetDouble(), placed.Width, 6);
            Assert.Equal(item.GetProperty("gap").GetDouble(), work.Bottom - (placed.Top + height), 6);
        }
        foreach (var item in fixture.RootElement.GetProperty("log").EnumerateArray())
        {
            var size = item.GetProperty("size");
            Assert.Equal(item.GetProperty("line").GetString(), OverlayPlacement.ScreenLog(item.GetProperty("number").GetInt32(),
                size[0].GetDouble(), size[1].GetDouble(),
                Enum.Parse<OverlayScreenReason>(item.GetProperty("reason").GetString()!, ignoreCase: true)));
        }
    }

    /// <summary>
    /// Kayıtlı yer yok, oyun penceresi ikinci ekranda (#1909): pencere o ekranın çalışma alanının altında ortada, yazı boyu o
    /// ekrana göre. Ekran çıkarıldıysa ana ekran; kayıt varsa oyun ekranına bakılmaz.
    /// </summary>
    [Fact]
    public void NothingSavedOpensOnTheGameWindowsScreen()
    {
        var large = new DisplayArea(@"\\.\DISPLAY2", new ScreenArea(1920, 0, 3840, 2160)) { Work = new ScreenArea(1920, 0, 3840, 2100) };
        var all = new ScreenArea(0, 0, 5760, 2160);
        var height = OverlayPlacement.Height(46, 2);
        var placed = OverlayPlacement.PlaceOnScreen(null, all, Work, Main.Area, 46, [Main, large], large.Name);
        Assert.Equal(large.Area, placed.Screen);
        Assert.Equal(2688, placed.Bounds.Width);
        Assert.Equal(1920 + (3840 - 2688) / 2.0, placed.Bounds.Left);
        Assert.Equal(2100 - 2100 * 0.04 - height, placed.Bounds.Top, 6);
        // Çalışma alanı okunamadıysa ekranın tamamı.
        var bare = OverlayPlacement.PlaceOnScreen(null, all, Work, Main.Area, 46, [Main, large with { Work = default }], large.Name);
        Assert.Equal(2160 - 2160 * 0.04 - height, bare.Bounds.Top, 6);
        // Oyun ana ekrandaysa ya da ekranı artık bağlı değilse bugünkü yer.
        var today = OverlayPlacement.PlaceOnScreen(null, all, Work, Main.Area, 46, [Main, large]);
        Assert.Equal(today, OverlayPlacement.PlaceOnScreen(null, all, Work, Main.Area, 46, [Main with { Work = Work }, large], Main.Name));
        Assert.Equal(OverlayPlacement.PlaceOnScreen(null, Screen, Work, Main.Area, 46, [Main]),
            OverlayPlacement.PlaceOnScreen(null, Screen, Work, Main.Area, 46, [Main], large.Name));
        // Kayıtlı yer her zaman önce gelir, bozuk kayıt da ana ekrana döner (eskisi gibi).
        var saved = OverlayPlacement.ToSave(200, 500, 1200, 500, 500, [Main, large])!;
        Assert.Equal(OverlayPlacement.PlaceOnScreen(saved, all, Work, Main.Area, 46, [Main, large]),
            OverlayPlacement.PlaceOnScreen(saved, all, Work, Main.Area, 46, [Main, large], large.Name));
        var broken = new OverlayBounds(double.NaN, 10, 900);
        Assert.Equal(Main.Area, OverlayPlacement.PlaceOnScreen(broken, all, Work, Main.Area, 46, [Main, large], large.Name).Screen);
    }

    /// <summary>Çeviri sürerken ekran çıkarılınca pencere görünmeyen yerde kalmaz: ana ekrana, ana ekranın boyuyla döner.</summary>
    [Fact]
    public void DisconnectedScreenBringsTheWindowBackToThePrimaryScreen()
    {
        var saved = OverlayPlacement.ToSave(2120, 900, 1400, 500, 500, [Main, Second])!;
        Assert.Equal(Second.Area, OverlayPlacement.PlaceOnScreen(saved, Both, Work, Main.Area, 46, [Main, Second]).Screen);
        var alone = OverlayPlacement.PlaceOnScreen(saved, Screen, Work, Main.Area, 46, [Main]);
        Assert.Equal(Main.Area, alone.Screen);
        Assert.InRange(alone.Bounds.Left, 0, 1920 - alone.Bounds.Width);
        Assert.InRange(alone.Bounds.Top, 0, 1080);
        // Kayıt silinmedi: ekran yeniden takılınca aynı yere döner.
        Assert.Equal(2120, OverlayPlacement.PlaceOnScreen(saved, Both, Work, Main.Area, 46, [Main, Second]).Bounds.Left);
    }

    /// <summary>Pencerenin ekranının çözünürlüğü düşünce ölçek yeni çözünürlüğe göre.</summary>
    [Fact]
    public void ResolutionChangeRescales()
    {
        var before = new DisplayArea(@"\\.\DISPLAY1", new ScreenArea(0, 0, 3840, 2160));
        var after = new DisplayArea(@"\\.\DISPLAY1", new ScreenArea(0, 0, 1280, 720));
        var saved = OverlayPlacement.ToSave(600, 1500, 2600, 600, 600, [before])!;
        var placed = OverlayPlacement.PlaceOnScreen(saved, after.Area, new ScreenArea(0, 0, 1280, 680), after.Area, 46, [after]);
        Assert.Equal(after.Area, placed.Screen);
        Assert.InRange(placed.Bounds.Width, 1, 1280);
        Assert.InRange(placed.Bounds.Top, -1, 720);
    }

    [Fact]
    public void HeightScaleIsClampedAndKept()
    {
        Assert.Equal(OverlayPlacement.SmallestHeightScale, OverlayPlacement.HeightScaleFor(10, 500));
        Assert.Equal(OverlayPlacement.LargestHeightScale, OverlayPlacement.HeightScaleFor(99999, 500));
        Assert.Equal(1, OverlayPlacement.HeightScaleFor(double.NaN, 500));
        Assert.Equal(1, OverlayPlacement.HeightScaleFor(400, 0));
        Assert.Equal(1, OverlayPlacement.ClampHeightScale(double.NaN));
        var placed = OverlayPlacement.Place(new OverlayBounds(100, 300, 1000) { HeightScale = 9 }, Screen, Work, Height);
        Assert.Equal(OverlayPlacement.LargestHeightScale, placed.HeightScale);
        // Eski kayıtta oran yok: 1.
        var old = System.Text.Json.JsonSerializer.Deserialize<OverlayBounds>("""{"Left":100,"Top":300,"Width":1000}""")!;
        Assert.Equal(1, old.HeightScale);
        Assert.Null(old.Screen);
    }

    /// <summary>Konumlandırma kaydedilmeden kapanırsa (Esc) ayar değişmez; Bitti, Enter ya da çift tık son yeri kaydeder.</summary>
    [Fact]
    public void EditIsSavedOnlyOnCommit()
    {
        var controller = AppControllerTests.Make();
        var before = controller.Settings.Overlay;
        controller.OverlayAdjusting = true;
        controller.OverlayDraft = new OverlayBounds(10, 20, 900);
        controller.CancelOverlayEdit();
        Assert.False(controller.OverlayAdjusting);
        Assert.Equal(before, controller.Settings.Overlay);

        controller.OverlayAdjusting = true;
        Assert.Null(controller.OverlayDraft);
        controller.OverlayDraft = new OverlayBounds(10, 20, 900) { Screen = @"\\.\DISPLAY1", ScreenLeft = 10, ScreenTop = 20 };
        controller.CommitOverlayEdit();
        Assert.False(controller.OverlayAdjusting);
        Assert.Equal(@"\\.\DISPLAY1", controller.Settings.Overlay?.Screen);
        Assert.Equal(900, controller.Settings.Overlay?.Width);
    }

    [Fact]
    public void HeightAndScaleStayPositive()
    {
        Assert.Equal(1, OverlayPlacement.Scale(0));
        Assert.Equal(1, OverlayPlacement.Scale(double.NaN));
        Assert.Equal(2, OverlayPlacement.Scale(2160));
        Assert.Equal(OverlayPlacement.Height(46, 1), OverlayPlacement.Height(0, 1));
        Assert.Equal(OverlayPlacement.Height(46, 1), OverlayPlacement.Height(-5, 1));
        Assert.True(OverlayPlacement.Height(36, 0.5) > 0);
    }
}
