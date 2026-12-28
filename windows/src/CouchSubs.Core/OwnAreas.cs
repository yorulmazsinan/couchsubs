// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;

namespace CouchSubs.Core;

/// <summary>
/// Kullanıcının kendi ek alanının kenarını aşan yazı (CS-HHF85X, CS-226Y95). Kendi alan ("Bildirim") bir görev kartının
/// ortasından geçince kart ikiye bölünüyordu: kendi alan içinde kalan parçayı kenarından kesik ("a store in Rockridge, bu /
/// which one."), otomatik ekran yazısı yalnız dışında kalan parçayı okuyor, iki yarım çeviri üst üste çiziliyordu. Artık
/// böyle yazıyı otomatik alan bütün olarak okur (<see cref="ScreenTextDetector"/>), kendi
/// alan o sırada yalnız o yazıyı bırakır (<see cref="OwnAreaYield"/>); alanın içindeki başka yazı kendi alanda kalır. Yazı
/// alanın tamamen içindeyse yalnız kendi alan okur. Mac/iPhone (OwnAreas.swift) ve Android (OwnAreas.kt) aynı kural ve eşikler.
/// </summary>
public static class OwnAreas
{
    /// <summary>
    /// Aynı satırın parçaları arasında en çok bu kadar satır boyu boşluk; boyları en çok <see cref="HeightRatio"/> kat farklı
    /// (haritanın iri "124 ft" yazısı yanındaki kartın satırı değildir).
    /// </summary>
    internal const double SideGap = 1.5, HeightRatio = 1.6;
    /// <summary>Alt alta satırlar arasında en çok bu kadar satır boyu boşluk ve dar olanın en az bu kadarı yan yana örtüşür.</summary>
    internal const double RowGap = 1.2, ColumnShare = 0.2;
    /// <summary>
    /// Satır alanın kenarını bu kadar satır boyundan az aşıyorsa içinde sayılır; yazı zaten bütün okunuyorsa (held) daha dar
    /// pay aranır (sınırdaki yazı iki okuyucu arasında gidip gelmesin).
    /// </summary>
    internal const double Slack = 0.5, HeldSlack = 0.2;
    internal const double Aspect = 16.0 / 9;
    internal const double BoxMargin = 0.01;

    /// <summary>Kullanıcının kendi ek alanı: otomatik bulunmamış, telefon, hazır alan, görev satırı, kenar bildirimi ve bilgi kutusu değil.</summary>
    public static bool IsOwn(WatchedArea area) => !area.PanelLifetime.HasValue && RegionWatcher.IsOwnArea(area);

    /// <summary>Oturum başındaki günlük satırı: "ek alanlar: Bildirim x 0,07-0,31 y 0,19-0,45; …"; kendi alan yoksa null.</summary>
    public static string? Summary(IEnumerable<WatchedArea> areas)
    {
        static string F(double value) => value.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');
        var own = areas.Where(IsOwn).Select(area =>
            $"{area.Name} x {F(area.Region.Left)}-{F(area.Region.Right)} y {F(area.Region.Top)}-{F(area.Region.Bottom)}").ToList();
        return own.Count == 0 ? null : "ek alanlar: " + string.Join("; ", own);
    }

    internal static string YieldLine(string name) => $"ek alan {name}: yazı alanın kenarını aşıyor, bütünü ekran yazısı okuyor";

    internal static string BackLine(string name) => $"ek alan {name}: kenarı aşan yazı kalktı, alanı yeniden kendisi okuyor";

    /// <summary>
    /// Satırlar (kareye oranla) kendi alanlara göre: <c>Cut</c> bir alanın kenarını aşan yazının (kart, paragraf, liste) bütün
    /// satırları, <c>Inside</c> bir alanın tamamen içindeki yazının satırları. Kalan satırlar alanların dışındadır ya da okuyan
    /// alanın kendisinde de kesiktir (<paramref name="clipped"/>: okuyan alanın kenarında kesilen satırlar; öyle yazı bütün
    /// okunmuş sayılmaz).
    /// </summary>
    internal static (List<int> Cut, List<int> Inside) Split(IReadOnlyList<TextBox?> boxes, IReadOnlyList<CropRegion> owns,
                                                            IReadOnlySet<int> clipped, bool held = false)
    {
        List<int> cut = [], inside = [];
        if (owns.Count == 0) return (cut, inside);
        foreach (var text in Texts(boxes))
        {
            if (text.Any(clipped.Contains)) continue;
            if (owns.Any(own => text.All(line => Holds(own, boxes[line]!.Value, held)))) inside.AddRange(text);
            else if (owns.Any(own => text.Any(line => Reaches(own, boxes[line]!.Value, held)))) cut.AddRange(text);
        }
        cut.Sort();
        inside.Sort();
        return (cut, inside);
    }

    /// <summary>
    /// Bilgi kutusunun (<see cref="InfoBox"/>) yazısı kendi alanın tamamen içinde: kutunun kenarında en az
    /// <see cref="BoxMargin"/> boş pay vardır.
    /// </summary>
    internal static bool HoldsBox(CropRegion own, CropRegion box)
    {
        const double x = BoxMargin / Aspect;
        return own.Left <= box.Left + x && own.Right >= box.Right - x && own.Top <= box.Top + BoxMargin && own.Bottom >= box.Bottom - BoxMargin;
    }

    /// <summary>Satırın en az yarısı kutulardan birinin içinde.</summary>
    internal static bool Covers(IEnumerable<TextBox> boxes, TextBox line)
    {
        var size = Math.Max(1e-9, (line.Right - line.Left) * (line.Bottom - line.Top));
        return boxes.Any(box =>
        {
            var w = Math.Min(box.Right, line.Right) - Math.Max(box.Left, line.Left);
            var h = Math.Min(box.Bottom, line.Bottom) - Math.Max(box.Top, line.Top);
            return w > 0 && h > 0 && w * h >= 0.5 * size;
        });
    }

    /// <summary>Aynı yazının satırları: yan yana parçalar ve alt alta satırlar.</summary>
    private static List<List<int>> Texts(IReadOnlyList<TextBox?> boxes)
    {
        var left = Enumerable.Range(0, boxes.Count).Where(index => boxes[index].HasValue).ToList();
        var result = new List<List<int>>();
        while (left.Count > 0)
        {
            List<int> text = [left[0]];
            left.RemoveAt(0);
            for (var at = 0; at < text.Count; at++)
            {
                var line = boxes[text[at]]!.Value;
                var near = left.Where(index => Together(line, boxes[index]!.Value)).ToList();
                text.AddRange(near);
                left.RemoveAll(near.Contains);
            }
            result.Add(text);
        }
        return result;
    }

    private static bool Together(TextBox a, TextBox b)
    {
        double ha = a.Bottom - a.Top, hb = b.Bottom - b.Top;
        double low = Math.Min(ha, hb), high = Math.Max(ha, hb);
        double v = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top), w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        if (v >= 0.5 * low) return high <= HeightRatio * low && -w * Aspect <= SideGap * high;
        return -v <= RowGap * high && w > 0 && w >= ColumnShare * Math.Min(a.Right - a.Left, b.Right - b.Left);
    }

    private static (double X, double Y) Pad(TextBox line, bool held)
    {
        var y = (held ? HeldSlack : Slack) * (line.Bottom - line.Top);
        return (y / Aspect, y);
    }

    private static bool Holds(CropRegion own, TextBox line, bool held)
    {
        var (x, y) = Pad(line, held);
        return line.Left >= own.Left - x && line.Right <= own.Right + x && line.Top >= own.Top - y && line.Bottom <= own.Bottom + y;
    }

    private static bool Reaches(CropRegion own, TextBox line, bool held)
    {
        var (x, y) = Pad(line, held);
        return line.Right > own.Left + x && line.Left < own.Right - x && line.Bottom > own.Top + y && line.Top < own.Bottom - y;
    }
}

/// <summary>
/// Kendi ek alanın kenarını aşan ve otomatik alanın GERÇEKTEN okuduğu yazılar (#1717 dersi: kimsenin okumadığı yazı
/// olmasın). Yazı çizilene dek kendi alan en çok <see cref="WaitMs"/> bekler (varsa kesik kutusu yerinde kalır), çizilince
/// kendi alan onu bırakır; otomatik alan yazıyı reddederse kendi alan hemen, yazı kaybolursa <see cref="HoldMs"/> sonra
/// yeniden okur. İş parçacığı güvenlidir (<see cref="RegionWatcher.Reset"/> başka iş parçacığından gelir).
/// </summary>
internal sealed class OwnAreaYield
{
    private sealed class Claim(long since)
    {
        /// <summary>Bütün okunan yazının blokları (kareye oranla) ve bunlardan çevirisi çizilenler.</summary>
        public IReadOnlyList<TextBox> Boxes = [];
        public IReadOnlyList<TextBox> Drawn = [];
        public long Since { get; } = since;
        public long Seen = since;
        /// <summary>Son okumada yazı yerindeydi.</summary>
        public bool Reading = true;
    }

    /// <summary>
    /// Bir kendi alanın o an bıraktığı yazı: çevirisi çizilen ve çizilmesi beklenen bloklar. <c>Key</c> değişince alan baştan
    /// okunur.
    /// </summary>
    internal sealed record Taken(IReadOnlyList<TextBox> Drawn, IReadOnlyList<TextBox> Waiting, string Key)
    {
        public bool IsEmpty => Key.Length == 0;
        public IEnumerable<TextBox> Boxes => Drawn.Concat(Waiting);
    }

    internal const long WaitMs = 2_000;
    internal const long HoldMs = 1_000;
    /// <summary>Reddedilen ya da hiç çizilmeyen yazıdan sonra bu kadar süre kendi alan beklemez (tekrarlanan ret okumayı durdurmasın).</summary>
    internal const long RestMs = 5_000;

    private readonly object gate = new();
    private readonly SortedDictionary<string, Claim> claims = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> yielding = [];
    private long? restUntil;

    /// <summary><paramref name="id"/> otomatik alanının böyle bir yazısı var.</summary>
    public bool Holds(string id)
    {
        lock (gate) return claims.ContainsKey(id);
    }

    public bool Any
    {
        get { lock (gate) return claims.Count > 0; }
    }

    /// <summary><paramref name="id"/> otomatik alanı okundu: kenarı aşan yazısının çizilecek blokları; boşsa böyle yazı yok.</summary>
    public void Read(string id, IReadOnlyList<TextBox> boxes, long now)
    {
        lock (gate)
        {
            claims.TryGetValue(id, out var claim);
            if (boxes.Count == 0)
            {
                if (claim is not null) claim.Reading = false;
                return;
            }
            if (claim is null) claims[id] = claim = new Claim(now);
            var drawn = claim.Drawn;
            claim.Drawn = [.. boxes.Where(box => OwnAreas.Covers(drawn, box))];
            claim.Boxes = boxes;
            claim.Reading = true;
            claim.Seen = now;
        }
    }

    /// <summary><paramref name="id"/> otomatik alanı bu turda önerildi; <paramref name="rendered"/>: çizili bloklarının yeri.</summary>
    public void Offered(string id, IReadOnlyList<TextBox> rendered, long now)
    {
        lock (gate)
        {
            if (!claims.TryGetValue(id, out var claim)) return;
            if (claim.Reading) claim.Seen = now;
            var drawn = claim.Drawn;
            claim.Drawn = [.. claim.Boxes.Where(box => OwnAreas.Covers(drawn, box) || OwnAreas.Covers(rendered, box))];
        }
    }

    /// <summary>Otomatik alanın yazısı reddedildi (kapalı tür, gürültü): kendi alan hemen yeniden okur.</summary>
    public void Reject(string id, long now)
    {
        lock (gate) if (claims.Remove(id)) restUntil = now + RestMs;
    }

    public void Expire(long now)
    {
        lock (gate)
            foreach (var (id, claim) in claims.Where(pair => now - pair.Value.Seen > HoldMs || now < pair.Value.Seen).ToList())
            {
                if (claim.Drawn.Count == 0) restUntil = now + RestMs;
                claims.Remove(id);
            }
    }

    /// <summary>Bu alanın şu an bıraktığı yazı.</summary>
    public Taken In(CropRegion region, long now)
    {
        bool Here(TextBox box) => box.Left < region.Right && box.Right > region.Left && box.Top < region.Bottom && box.Bottom > region.Top;
        List<TextBox> drawn = [], waiting = [];
        List<string> key = [];
        lock (gate)
            foreach (var (id, claim) in claims)
            {
                var shown = claim.Drawn.Where(Here).ToList();
                var waits = now - claim.Since <= WaitMs && now >= (restUntil ?? now);
                var awaited = waits ? claim.Boxes.Where(box => Here(box) && !OwnAreas.Covers(claim.Drawn, box)).ToList() : [];
                if (shown.Count == 0 && awaited.Count == 0) continue;
                drawn.AddRange(shown);
                waiting.AddRange(awaited);
                key.Add(awaited.Count == 0 ? id : id + "?");
            }
        return new Taken(drawn, waiting, string.Join(' ', key));
    }

    /// <summary>
    /// <paramref name="id"/> kendi alanının bıraktığı yazılar: değiştiyse önceki anahtar (yoksa boş), değişmediyse null.
    /// </summary>
    public string? Switch(string id, string key)
    {
        lock (gate)
        {
            var before = yielding.GetValueOrDefault(id, "");
            if (before == key) return null;
            if (key.Length == 0) yielding.Remove(id);
            else yielding[id] = key;
            return before;
        }
    }

    /// <summary>Artık okunmayan kendi alanlar unutulur.</summary>
    public void Keep(IReadOnlyCollection<string> ids)
    {
        lock (gate)
            foreach (var id in yielding.Keys.Where(id => !ids.Contains(id)).ToList()) yielding.Remove(id);
    }

    /// <summary>Okunan yazılar unutulur (telefon açıldı, görüntü alanı değişti); kendi alanlar sonraki turda yeniden okunur.</summary>
    public void Clear()
    {
        lock (gate) claims.Clear();
    }

    public void Reset()
    {
        lock (gate)
        {
            claims.Clear();
            yielding.Clear();
            restUntil = null;
        }
    }
}
