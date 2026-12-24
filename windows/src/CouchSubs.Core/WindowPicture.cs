// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// Görüntü bilgisayardaki bir pencereden (yakalama kartı programı, OBS, chiaki) okunurken programın oyunu gösterdiği
/// dikdörtgen (CS-BZR3ZC). Okunan kare pencerenin tamamıdır: programın Türkçe bilgi paneli ("Sinyal", "Toplam bit hızı",
/// "Video gürültü azaltma"), düğmeleri ve başlık çubuğu da oyunla birlikte okunuyordu. Panel konsolun Türkçe arayüzü (#1576)
/// sanılıp bütün ekran yazısı çevirisi kapanıyor, İngilizce sanılan satırları da çevrilip oyunun üstüne çiziliyordu.
/// <para>
/// Yazıya bakılmaz: programın arayüzü yerinde durur, oyun oynar. Kare kaba bir ızgaraya bölünür; oyun oynadıkça değişen
/// gözler toplanır ve konsolun görüntüsü gibi 16:9 olan, kenarları keskin dikdörtgen bulunur (<see cref="Find"/>). Dışında
/// kalan satırlar ekran yazısı sayılmaz (<see cref="Inside"/>). Konsolun Türkçe ana ekranı bu dikdörtgenin içinde olduğu için
/// eskisi gibi tanınır.
/// </para>
/// <para>
/// Emin olunamıyorsa <see cref="Region"/> null'dır, hiçbir satır atılmaz: görüntü pencerenin çoğunu kaplıyor, oyun
/// duruyor, dikdörtgen 16:9 değil ya da pencere kendisi 16:9 (oyunun kendi menüsündeki küçük önizleme programın görüntüsü
/// sanılmasın). Bulunan yer pencerenin boyuna göre saklanır: tam ekrandan aynı boya dönünce, dışı aynıysa hemen kullanılır.
/// Mac'te aynı kurallar WindowPicture.swift; ortak deneme dosyası core/Tests/CouchSubsCoreTests/Fixtures/window-picture.json.
/// </para>
/// </summary>
public sealed class WindowPicture
{
    public const int Columns = 80, Rows = 50;
    /// <summary>Gözün bir kenarındaki örnek nokta sayısı.</summary>
    public const int Samples = 3;
    /// <summary>İki örnek arası en az süre.</summary>
    public const int SampleIntervalMs = 250;
    /// <summary>Noktanın değişmiş sayılacağı parlaklık farkı (yakalama kartının gürültüsü bunun altında).</summary>
    public const int PointChange = 12;
    /// <summary>Gözün değişmiş sayılması için değişen nokta.</summary>
    public const int CellPoints = 2;
    /// <summary>Gözün oynayan görüntü sayılması için değişim sayısı.</summary>
    public const int LiveChanges = 3;
    /// <summary>Dikdörtgen kareye oranla en az bu kadar yer kaplar.</summary>
    public const double MinArea = 0.35;
    /// <summary>Dikdörtgenin dışında en az bir yanda kalan göz sırası.</summary>
    public const int MinMargin = 2;
    /// <summary>Dikdörtgenin 16:9'dan en büyük göreli sapması (göz boyu kadar pay).</summary>
    public const double ShapeTolerance = 0.08;
    /// <summary>Pencerenin kendisi bu kadar 16:9 ise dikdörtgen aranmaz.</summary>
    public const double FrameTolerance = 0.01;
    private const double Shape = 16.0 / 9;
    private const double TrimShare = 0.5, InsideShare = 0.8, InnerEdge = 0.6, OuterEdge = 0.25, OutsideShare = 0.25;
    /// <summary>Dışarının bu payı bir örnekte birden değişirse (panel kapandı, yerleşim değişti) dikdörtgen bırakılır.</summary>
    public const double JumpShare = 0.5;
    /// <summary>Dışarının oynayan payı bir gözetim aralığında bunu aşarsa dikdörtgen bırakılır.</summary>
    public const double LooseShare = 0.4;
    /// <summary>Dışarının gözetim aralığı (örnek sayısı).</summary>
    public const int WatchSamples = 40;
    /// <summary>Saklanan yer, dışındaki gözlerin en az bu payı aynıysa kullanılır.</summary>
    public const double SameShare = 0.6;
    /// <summary>Saklanan en çok pencere boyu.</summary>
    private const int MaxKnown = 4;

    /// <summary>Izgarada bir dikdörtgen (sağ ve alt dahil değil).</summary>
    internal readonly record struct Cells(int Left, int Top, int Right, int Bottom)
    {
        public int Count => (Right - Left) * (Bottom - Top);
        public bool Holds(int column, int row) => column >= Left && column < Right && row >= Top && row < Bottom;
        public bool Near(Cells other) => Math.Abs(Left - other.Left) <= 1 && Math.Abs(Top - other.Top) <= 1
            && Math.Abs(Right - other.Right) <= 1 && Math.Abs(Bottom - other.Bottom) <= 1;
        public CropRegion Region => new((double)Top / Rows, (double)Bottom / Rows, (double)Left / Columns, (double)Right / Columns);
    }

    private sealed record Known(Cells Cells, byte[] Points);

    private readonly object gate = new();
    private readonly Dictionary<(int Width, int Height), Known> known = [];
    private readonly byte[] changes = new byte[Columns * Rows];
    private byte[]? last;
    private (int Width, int Height) size;
    private long? lastSample;
    private Cells? found;
    private Cells? candidate;
    private int watched;

    /// <summary>Günlük satırları (dikdörtgen bulundu, hatırlandı, bırakıldı).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Programın oyunu gösterdiği yer (kareye oranla); bilinmiyorsa null.</summary>
    public CropRegion? Region { get { lock (gate) return found?.Region; } }

    /// <summary>Yeni oturum ya da başka pencere: ölçüm baştan başlar, boylara göre saklanan yerler kalır.</summary>
    public void Restart()
    {
        lock (gate) Begin((0, 0));
    }

    /// <summary>Her karede çağrılır; örnek zamanı geldiyse kareyi ölçer. Dönen değer <see cref="Region"/>.</summary>
    public CropRegion? Observe(Frame frame, long now)
    {
        lock (gate)
        {
            if (frame.Width < Columns || frame.Height < Rows || !frame.IsConsistent) return found?.Region;
            if (size == (frame.Width, frame.Height) && lastSample is { } before && now >= before && now - before < SampleIntervalMs)
                return found?.Region;
        }
        return Observe(Points(frame), frame.Width, frame.Height, now);
    }

    /// <summary>Izgaranın örnek noktaları (<see cref="Columns"/> × <see cref="Samples"/> genişlikte parlaklıklar) ile ölçüm.</summary>
    internal CropRegion? Observe(byte[] points, int width, int height, long now)
    {
        string? line = null;
        CropRegion? region;
        lock (gate)
        {
            lastSample = now;
            if (size != (width, height))
            {
                Begin((width, height));
                lastSample = now;
                last = points;
                if (known.TryGetValue(size, out var kept) && SameOutside(kept, points))
                {
                    found = kept.Cells;
                    line = $"okunan pencere: oyunun görüntü alanı hatırlandı ({Describe(kept.Cells)}), dışındaki yazılar ekran yazısı sayılmıyor";
                }
            }
            else if (last is { } previous)
            {
                last = points;
                var changed = Changed(previous, points);
                for (var i = 0; i < changes.Length; i++)
                    if (changed[i] && changes[i] < byte.MaxValue) changes[i]++;
                if (found is { } cells) line = Watch(cells, changed);
                else if (Find(changes, width, height) is { } next)
                {
                    if (candidate is { } first && first.Near(next))
                    {
                        found = next;
                        candidate = null;
                        Array.Clear(changes);
                        watched = 0;
                        if (known.Count >= MaxKnown && !known.ContainsKey(size)) known.Clear();
                        known[size] = new Known(next, points);
                        line = $"okunan pencere: oyunun görüntü alanı bulundu ({Describe(next)}), dışındaki yazılar ekran yazısı sayılmıyor";
                    }
                    else candidate = next;
                }
                else candidate = null;
            }
            else last = points;
            region = found?.Region;
        }
        if (line is not null) Log?.Invoke(line);
        return region;
    }

    private void Begin((int Width, int Height) next)
    {
        size = next;
        last = null;
        lastSample = null;
        found = null;
        candidate = null;
        watched = 0;
        Array.Clear(changes);
    }

    /// <summary>Bulunan yer hâlâ geçerli mi: dışarısı topluca değiştiyse ya da oynamaya başladıysa bırakılır.</summary>
    private string? Watch(Cells cells, bool[] changed)
    {
        var outside = changes.Length - cells.Count;
        int jumped = 0, live = 0;
        for (var row = 0; row < Rows; row++)
            for (var column = 0; column < Columns; column++)
            {
                if (cells.Holds(column, row)) continue;
                var index = row * Columns + column;
                if (changed[index]) jumped++;
                if (changes[index] >= LiveChanges) live++;
            }
        if (jumped >= outside * JumpShare || live > outside * LooseShare)
        {
            Begin(size);
            known.Remove(size);
            return "okunan pencere: oyunun görüntü alanı bırakıldı (pencerenin yerleşimi değişti), bütün pencere okunuyor";
        }
        if (++watched >= WatchSamples)
        {
            watched = 0;
            Array.Clear(changes);
        }
        return null;
    }

    private static bool SameOutside(Known kept, byte[] points)
    {
        var changed = Changed(kept.Points, points);
        int same = 0, outside = 0;
        for (var row = 0; row < Rows; row++)
            for (var column = 0; column < Columns; column++)
            {
                if (kept.Cells.Holds(column, row)) continue;
                outside++;
                if (!changed[row * Columns + column]) same++;
            }
        return outside > 0 && same >= outside * SameShare;
    }

    private static bool[] Changed(byte[] before, byte[] after)
    {
        var changed = new bool[Columns * Rows];
        const int width = Columns * Samples;
        for (var row = 0; row < Rows; row++)
            for (var column = 0; column < Columns; column++)
            {
                var points = 0;
                for (var y = 0; y < Samples; y++)
                    for (var x = 0; x < Samples; x++)
                    {
                        var index = (row * Samples + y) * width + column * Samples + x;
                        if (Math.Abs(before[index] - after[index]) > PointChange) points++;
                    }
                changed[row * Columns + column] = points >= CellPoints;
            }
        return changed;
    }

    /// <summary>
    /// Oynayan gözlerin (en az <see cref="LiveChanges"/> değişim) oluşturduğu 16:9 dikdörtgen; yoksa null. Kareden başlanır,
    /// en az oynayan kenar atıla atıla görüntünün kenarına varılır. Kenarlar keskin olmalı (hemen içi oynar, hemen dışı durur),
    /// dışarıda yalnız değişen sayı ve çizelge kadar oynama olabilir.
    /// </summary>
    internal static Cells? Find(byte[] changes, int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        var frame = (double)width / height;
        if (Math.Abs(frame - Shape) / Shape <= FrameTolerance) return null;
        bool Live(int column, int row) => changes[row * Columns + column] >= LiveChanges;
        double RowShare(int row, Cells c) { var n = 0; for (var x = c.Left; x < c.Right; x++) if (Live(x, row)) n++; return (double)n / (c.Right - c.Left); }
        double ColumnShare(int column, Cells c) { var n = 0; for (var y = c.Top; y < c.Bottom; y++) if (Live(column, y)) n++; return (double)n / (c.Bottom - c.Top); }

        var cells = new Cells(0, 0, Columns, Rows);
        while (true)
        {
            double top = RowShare(cells.Top, cells), bottom = RowShare(cells.Bottom - 1, cells);
            double left = ColumnShare(cells.Left, cells), right = ColumnShare(cells.Right - 1, cells);
            var least = Math.Min(Math.Min(top, bottom), Math.Min(left, right));
            if (least >= TrimShare) break;
            if (top == least) cells = cells with { Top = cells.Top + 1 };
            else if (bottom == least) cells = cells with { Bottom = cells.Bottom - 1 };
            else if (left == least) cells = cells with { Left = cells.Left + 1 };
            else cells = cells with { Right = cells.Right - 1 };
            if (cells.Count < MinArea * Columns * Rows) return null;
        }
        if (Math.Max(Math.Max(cells.Left, Columns - cells.Right), Math.Max(cells.Top, Rows - cells.Bottom)) < MinMargin) return null;
        var shape = frame * (cells.Right - cells.Left) / Columns * Rows / (cells.Bottom - cells.Top);
        if (Math.Abs(shape - Shape) / Shape > ShapeTolerance) return null;
        if (RowShare(cells.Top, cells) < InnerEdge || RowShare(cells.Bottom - 1, cells) < InnerEdge
            || ColumnShare(cells.Left, cells) < InnerEdge || ColumnShare(cells.Right - 1, cells) < InnerEdge) return null;
        if ((cells.Top > 0 && RowShare(cells.Top - 1, cells) > OuterEdge) || (cells.Bottom < Rows && RowShare(cells.Bottom, cells) > OuterEdge)
            || (cells.Left > 0 && ColumnShare(cells.Left - 1, cells) > OuterEdge)
            || (cells.Right < Columns && ColumnShare(cells.Right, cells) > OuterEdge)) return null;
        int inside = 0, outside = 0;
        for (var row = 0; row < Rows; row++)
            for (var column = 0; column < Columns; column++)
                if (Live(column, row)) { if (cells.Holds(column, row)) inside++; else outside++; }
        if (inside < InsideShare * cells.Count || outside > OutsideShare * (changes.Length - cells.Count)) return null;
        return cells;
    }

    /// <summary>Karenin örnek noktalarının parlaklığı.</summary>
    internal static byte[] Points(Frame frame)
    {
        const int width = Columns * Samples, height = Rows * Samples;
        var points = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var line = (int)((y + 0.5) * frame.Height / height) * frame.Stride;
            for (var x = 0; x < width; x++)
            {
                var p = line + (int)((x + 0.5) * frame.Width / width) * 4;
                points[y * width + x] = (byte)((299 * frame.Pixels[p + 2] + 587 * frame.Pixels[p + 1] + 114 * frame.Pixels[p]) / 1000);
            }
        }
        return points;
    }

    private static string Describe(Cells cells)
    {
        var region = cells.Region;
        static string Percent(double value) => Math.Round(value * 100).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"soldan %{Percent(region.Left)}-{Percent(region.Right)}, üstten %{Percent(region.Top)}-{Percent(region.Bottom)}";
    }

    /// <summary>
    /// <paramref name="reading"/>'in (satır kutuları <paramref name="region"/>'a oranla) merkezi görüntünün içinde olan satırları
    /// ve atılan satır sayısı. Kutusu bilinmeyen satır kalır; <paramref name="picture"/> null ise okuma olduğu gibi.
    /// </summary>
    public static (Reading Kept, int Dropped) Inside(Reading reading, CropRegion region, CropRegion? picture)
    {
        if (picture is null) return (reading, 0);
        var kept = reading.Lines.Where(line =>
        {
            if (line.Box is not { } box) return true;
            var x = region.Left + (box.Left + box.Right) / 2 * (region.Right - region.Left);
            var y = region.Top + (box.Top + box.Bottom) / 2 * (region.Bottom - region.Top);
            return x >= picture.Left && x <= picture.Right && y >= picture.Top && y <= picture.Bottom;
        }).ToList();
        return kept.Count == reading.Lines.Count ? (reading, 0) : (new Reading(kept), reading.Lines.Count - kept.Count);
    }

    /// <summary>Görüntünün dışında kalan dört şerit: otomatik ekran yazısı bulucusunda dışlanır (<see cref="ScreenTextDetector.Sample"/>).</summary>
    public static IReadOnlyList<CropRegion> Outside(CropRegion? picture) => picture is null ? [] :
    [
        new(0, picture.Top, 0, 1), new(picture.Bottom, 1, 0, 1),
        new(picture.Top, picture.Bottom, 0, picture.Left), new(picture.Top, picture.Bottom, picture.Right, 1),
    ];
}
