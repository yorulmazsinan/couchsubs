// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// Görev/hedef satırı altyazıdan ayrı, kendi yerinde: altyazı hattının altyazı bloğundan çıkardığı satırlardan
/// (<see cref="StickyRows.Removed"/>) konuşan adı taşımayan ve en az <see cref="SettleMs"/> ekranda kalan satırlar görevdir.
/// Bölgesi "auto-mission" ek alanı olarak sürekli okunur, çevirisi özgün stilinde kendi yerinde görünür (RegionWatcher).
/// Görev yerinde durdukça bölge değişmez: altyazı her değiştiğinde görev kutusu yeniden gönderilmez, yanıp sönmez.
/// Mac/iPhone (MissionLine.swift) ve Android (MissionLine.kt) aynı kuralları uygular.
/// </summary>
/// <param name="english">Oyunun dili İngilizce mi (<see cref="OcrNoise.IsCrumb"/>).</param>
public sealed class MissionLine(bool english = true)
{
    public const string AreaId = "auto-mission";
    /// <summary>Satır bu kadar ekranda kalınca görev sayılır.</summary>
    public const int SettleMs = 3000;
    /// <summary>Bu kadar görülmeyen satır ekrandan kalkmış sayılır.</summary>
    public const int ForgetMs = 1500;
    /// <summary>
    /// Görev sayılmış (kendi kutusunda gösterilen) satır ancak bu kadar görülmezse kalkar (histerezis): tek okumada ya da
    /// kamera geçişinde kaçan görev satırının kutusu kalkıp gelmez (Sinan Bey, GTA 6 beta.105; Mac/iPhone ve Android aynı).
    /// </summary>
    public const int HoldMs = 4000;
    /// <summary>
    /// Görev çevirisinin kutusu: koyu kehribar zemin, beyaz yazı. Kullanıcı bildirimi (beta.100): görev yazısının Türkçesi
    /// altyazıyla ve öbür ekran yazılarıyla aynı görünüyor, hangisinin görev olduğu anlaşılmıyordu. TV ve önizlemeler bu
    /// zemini öğenin Style'ından çizer (Mac/iPhone: MissionLine.style, Android: MissionLine.STYLE).
    /// </summary>
    public static readonly PhoneTextStyle Style = new("#7A4E00", "#FFFFFF");
    /// <summary>Görev çevirisinin başındaki hedef imi (yaygın yazı tiplerinde bulunan dolu üçgen; emoji değildir).</summary>
    public const string Marker = "\u25BA ";

    private sealed class Track(string text, string source, long since, TextBox box)
    {
        public string Text { get; set; } = text;
        public string Source { get; set; } = source;
        public long Since { get; } = since;
        public long LastSeen { get; set; } = since;
        public TextBox Box { get; set; } = box;
        /// <summary>Görev sayıldı (SettleMs doldu): HoldMs histerezisi ve Claim uygulanır.</summary>
        public bool Settled { get; set; }
        /// <summary>
        /// Yeriyle görev sayıldı (<see cref="IsObjectiveRow"/>): konuşmanın altındaki satırda duruyor. Satırın öbür okunuşları
        /// onundur.
        /// </summary>
        public bool Early { get; set; }
    }

    private readonly List<Track> tracks = [];

    /// <summary>
    /// Görev sayılmış satırlar ekrandan kalktıktan sonra da hatırlanır (en çok <see cref="KnownCount"/>, son görülmeden
    /// <see cref="KnownMs"/>). GitHub #1735 (Windows beta.123–125, GTA 6): görev yazısı ("Find a way into the bunker")
    /// karanlık sahnede okumadan kaçıp geri geldikçe, duraklatma menüsünden ya da konuşmadan sonra yeniden belirdikçe
    /// görev kutusu <see cref="HoldMs"/> sonra unutuluyor, satır her dönüşünde yeniden altyazı olarak gösteriliyordu (9
    /// dakikada 26 kez). Hatırlanan görev aynı yerde (dikeyde) yeniden okununca altyazı olmaz (<see cref="Claim"/>), beklemeden
    /// görev kutusunda gösterilir (<see cref="Observe"/>). Cümle sonu imiyle biten satır (konuşma) hatırlanmaz: GTA 6 görev
    /// yazıları noktasızdır, yanlışlıkla görev sayılan bir konuşma sonradan altyazıdan düşmesin. Mac/iPhone ve Android aynı.
    /// </summary>
    private sealed class Known(string text, TextBox box, long seen)
    {
        public string Text { get; set; } = text;
        public TextBox Box { get; set; } = box;
        public long LastSeen { get; set; } = seen;
    }

    private readonly List<Known> known = [];
    /// <summary>Hatırlanan görev bu kadar görülmezse unutulur (on dakika).</summary>
    public const int KnownMs = 600_000;
    /// <summary>En çok bu kadar görev hatırlanır (en eskisi düşer).</summary>
    public const int KnownCount = 8;
    /// <summary>
    /// Görevin yarım okunuşu ("Fitld a way into the"): görev metninin başıyla bu benzerlikte ve en az yarısı kadar uzunsa
    /// aynı satır sayılır (karanlıkta sağ ucu okunmayan görev yarım haliyle altyazıya düşmesin).
    /// </summary>
    public const double PartSimilarity = 0.8;
    /// <summary>Yarım okunuş en az bu kadar harf/boşluk taşımalı.</summary>
    public const int PartMinLength = 8;

    /// <summary>Konuşmanın alt kenarı (karede; en yenisi sonda) ve satırı: <see cref="Hear"/> öğretir, <see cref="SpeechFloor"/> kullanır.</summary>
    private readonly List<(string Text, double Bottom)> heard = [];
    /// <summary>Konuşmanın yeri en az bu kadar ayrı satırdan öğrenilir; öğrenilene dek satır yeriyle görev sayılmaz.</summary>
    public const int FloorMinimum = 3;
    /// <summary>Son bu kadar konuşma satırına bakılır.</summary>
    public const int FloorCount = 12;

    /// <summary>Okunan satır görev metninin kendisi ya da yarım (baştan) okunuşu mu.</summary>
    internal static bool SameObjective(string objective, string text)
    {
        if (TextMatch.IsSimilar(objective, text)) return true;
        if (text.Length < PartMinLength || text.Length >= objective.Length || 2 * text.Length < objective.Length) return false;
        return TextMatch.IsSimilar(objective[..text.Length], text, PartSimilarity);
    }

    /// <summary>Satır (kutusu karede) görevin yerinde mi: dikeyde en az yarı yüksekliği kadar örtüşür.</summary>
    private static bool SamePlace(TextBox placed, TextBox box)
    {
        var height = Math.Min(placed.Bottom - placed.Top, box.Bottom - box.Top);
        var overlap = Math.Min(placed.Bottom, box.Bottom) - Math.Max(placed.Top, box.Top);
        return overlap >= 0.5 * height;
    }

    /// <summary>Görevin karedeki bölgesi; görev yoksa null.</summary>
    public CropRegion? Region { get; private set; }

    /// <summary>
    /// Ekranda duran görev satırlarının karedeki yeri (<see cref="SettleMs"/> dolmadan da): TV ve OBS sayfası altyazı
    /// kutusunu bunun üstüne taşır, kutu oyundaki görev satırını örtmez. Kullanıcı bildirimi (X, beta.100–104, GTA 6):
    /// "Örtsün"de iki satırlık Türkçe İngilizce satırın ortasına göre büyüyor, alttaki görev satırının ("Get in the
    /// speedboat") üst yarısını kapatıyordu. Okuma kutusunun küçük oynaması değer değiştirmez. Mac/iPhone ve Android aynı.
    /// </summary>
    public TextBox? Clearance { get; private set; }

    /// <summary>
    /// Son <see cref="Observe"/>'da <see cref="SettleMs"/> dolmadan ekrandan kalkan (görev sayılmayan) satırlar, özgün
    /// metinleriyle; altyazı günlüğü için. Mac/iPhone ve Android aynıdır.
    /// </summary>
    public IReadOnlyList<string> Dropped { get; private set; } = [];

    /// <summary>
    /// Altyazı bloğundan çıkarılan satırlar (yeri <paramref name="area"/>'ya oranla). Görev bölgesi değiştiyse true.
    /// </summary>
    public bool Observe(IReadOnlyList<TextLine> removed, TextBox area, long time)
    {
        foreach (var line in removed)
        {
            if (line.Box is not { } box || SpeakerPrefix.Parse(line.Text) is not null) continue;
            var text = TextMatch.Normalize(line.Text);
            if (text.Length < 3) continue;
            var placed = box.PlacedIn(area);
            var early = IsObjectiveRow(placed) && OpensObjective(line.Text);
            // Aynı satırdaki görevin başka okunuşu (yarım, bozuk) ya da yerine gelen yeni görev (#1978).
            var row = LiveRow(placed) ?? (early
                ? tracks.FirstOrDefault(item => SamePlace(placed, item.Box) && RelationOf(line.Text, item.Source) != Relation.Other)
                : null);
            if (row is not null)
            {
                var relation = RelationOf(line.Text, row.Source);
                if (relation == Relation.Other && early)
                {
                    tracks[tracks.IndexOf(row)] = Fresh(text, line.Text, time, placed);
                    continue;
                }
                (row.LastSeen, row.Settled, row.Early) = (time, true, true);
                if (relation == Relation.Other) continue;
                row.Box = row.Box.Union(Widened(placed));
                if (relation == Relation.Fuller) (row.Text, row.Source) = (text, line.Text);
                continue;
            }
            // Konuşmanın altında, görev fiiliyle başlayan imsiz satır: beklemeden görev.
            if (early)
            {
                tracks.Add(Fresh(text, line.Text, time, placed));
                continue;
            }
            if (!IsCandidate(line.Text, placed, english)) continue;
            var track = tracks.FirstOrDefault(item => SameObjective(item.Text, text));
            if (track is null)
            {
                tracks.Add(track = new Track(text, line.Text, time, placed));
                // Hatırlanan görev geri geldi: beklemeden görev kutusunda.
                if (known.Any(item => SamePlace(placed, item.Box) && SameObjective(item.Text, text))) track.Settled = true;
            }
            track.LastSeen = time;
            track.Box = placed;
        }
        var gone = tracks.Where(item => time - item.LastSeen > (item.Settled ? HoldMs : ForgetMs)).ToList();
        Dropped = [.. gone.Where(item => !item.Settled && item.LastSeen - item.Since < SettleMs).Select(item => item.Source)];
        tracks.RemoveAll(gone.Contains);
        foreach (var item in tracks.Where(item => time - item.Since >= SettleMs)) item.Settled = true;
        Remember(time);
        // Yeriyle bilinen görev varken bölge yalnız onundur: sabit satır sanılan konuşma satırı ("importing it was the only
        // way…") bölgeye katılınca görev kutusunda konuşmanın kırıntısı ("on.") çevriliyordu (#1978).
        var rows = tracks.Any(item => item.Early) ? tracks.Where(item => item.Early).ToList() : tracks;
        TextBox? shown = rows.Count == 0 ? null : rows.Select(item => item.Box).Aggregate((a, b) => a.Union(b));
        if (shown is not { } visible || Clearance is not { } kept || !Near(visible, kept)) Clearance = shown;
        var settled = rows.Where(item => item.Settled).ToList();
        CropRegion? next = null;
        if (settled.Count > 0)
        {
            var union = settled.Select(item => item.Box).Aggregate((a, b) => a.Union(b));
            var line = settled.Min(item => item.Box.Bottom - item.Box.Top);
            next = new CropRegion(Math.Max(0, union.Top - 0.35 * line), Math.Min(1, union.Bottom + 0.35 * line),
                                  Math.Max(0, union.Left - 0.01), Math.Min(1, union.Right + 0.01));
            // Okuma kutusunun küçük oynaması bölgeyi değiştirmez (bölge değişirse görev yeniden okunur).
            if (Region is { } current && Within(next, current, line * 0.5)) next = current;
        }
        if (next == Region) return false;
        Region = next;
        return true;
    }

    /// <summary>
    /// Satır (kutusu karede) görev olabilir mi. Görev satırı ortadadır ve sözcüklerden oluşur; ekranın bir yanındaki HUD
    /// yazısı (<see cref="ScreenNotices.IsNotice(TextBox)"/>: GTA 6'da arama kartının yanındaki küçük yazı) ya da okuma
    /// kırıntısı (<see cref="OcrNoise.IsCrumb"/>) görev sayılıp kendi yerinde çevrilmez. Kullanıcı bildirimi (GitHub #882,
    /// GTA 6): telefon araması sürerken arama kartının yanında "kulaklı ar." diye küçük bir çeviri kutusu çıkıyordu.
    /// </summary>
    public static bool IsCandidate(string text, TextBox box, bool english = true) =>
        !ScreenNotices.IsNotice(box) && !OcrNoise.IsCrumb(text, english);

    /// <summary>
    /// Görev sayılmış satırın okumadaki yeni okunuşları okumadan çıkarılır (Kept) ve görev satırı olarak Observe'a verilir
    /// (Claimed): görev tek başına kaldığında ya da ıskadan sonra döndüğünde altyazı kutusunda çevrilmez, sabit satır
    /// süzgeci de konuşmayı görev saymaz. Aynı yazı (TextMatch.IsSimilar), görevin yerinde (dikeyde örtüşür); konuşan adlı
    /// satır alınmaz (Mac/iPhone: MissionLine.claim, Android aynı). Yeriyle görev sayılan satır (<see cref="IsObjectiveRow"/> ve
    /// <see cref="OpensObjective"/>; GitHub #1978) ilk okunuşundan, onun yerinde duran adsız okunuşlar da
    /// (<see cref="LiveRow"/>) görev ekranda oldukça alınır.
    /// </summary>
    public (Reading Kept, IReadOnlyList<TextLine> Claimed) Claim(Reading reading, TextBox area)
    {
        var shown = tracks.Where(item => item.Settled).Select(item => (item.Text, item.Box))
            .Concat(known.Select(item => (item.Text, item.Box))).ToList();
        if (shown.Count == 0 && SpeechFloor is null) return (reading, []);
        var kept = new List<TextLine>();
        var claimed = new List<TextLine>();
        foreach (var line in reading.Lines)
        {
            if (line.Box is not { } box || SpeakerPrefix.Parse(line.Text) is not null) { kept.Add(line); continue; }
            var placed = box.PlacedIn(area);
            var text = TextMatch.Normalize(line.Text);
            var ours = (text.Length >= 3 && shown.Any(track => SamePlace(placed, track.Box) && SameObjective(track.Text, text)))
                || (IsObjectiveRow(placed) && !IsWrapped(line, reading) && (LiveRow(placed) is not null || OpensObjective(line.Text)));
            (ours ? claimed : kept).Add(line);
        }
        return claimed.Count == 0 ? (reading, []) : (new Reading(kept), claimed);
    }

    /// <summary>Görev sayılan (cümle sonu imsiz) satırları hatırlar; uzun süre görülmeyenleri unutur.</summary>
    private void Remember(long time)
    {
        foreach (var item in tracks.Where(item => item.Settled && !SubtitleStabilizer.EndsSentence(item.Source) && !IsBare(item.Source)))
        {
            var hit = known.FirstOrDefault(entry => SameObjective(entry.Text, item.Text) || SameObjective(item.Text, entry.Text));
            if (hit is null) known.Add(hit = new Known(item.Text, item.Box, time));
            else if (item.Text.Length > hit.Text.Length) hit.Text = item.Text;
            hit.Box = item.Box;
            hit.LastSeen = time;
        }
        known.RemoveAll(item => time - item.LastSeen > KnownMs);
        while (known.Count > KnownCount) known.Remove(known.MinBy(item => item.LastSeen)!);
    }

    // Görevin yeri (#1978)

    /// <summary>Yeriyle görev sayılan satırın yeni izi.</summary>
    private static Track Fresh(string text, string source, long time, TextBox placed) =>
        new(text, source, time, Widened(placed)) { Settled = true, Early = true };

    /// <summary>
    /// Seçilen altyazı bloğu (yeri <paramref name="area"/>'ya oranla) konuşmanın yerini öğretir: en alttaki satır konuşan adı ya
    /// da cümle sonu imi taşıyorsa alt kenarı. Görev biçimli satır (<see cref="OpensObjective"/>) öğretmez.
    /// </summary>
    /// <remarks>
    /// GitHub #1978 (Windows beta.135, GTA 6): görev yazısı sabit satır süzgecine (<see cref="StickyRows"/>) girene dek altyazı
    /// gibi çevriliyor, içindeki renkli ad her karede başka okunduğu için her okunuşu yeni altyazı oluyordu ("Wait for" / "Wait
    /// for I" / "Wait for Dr. Merle"; "Go to" / "Go to Catalan Key" / "Cataian Ke."). Üstelik altyazı hattının okuduğu görev 6 sn
    /// boyunca altyazının yankısı sayılıyor (<see cref="SubtitleEcho"/>), görev kutusu da boş kalıyordu. GTA 6 konuşmasının son
    /// satırı hep aynı yükseklikte biter, görev yazısı onun altındaki satırdadır; biçim tek başına yetmez ("Go to hell", "Follow
    /// me" de fiille başlar ve OCR noktayı kaçırabilir). Bu yüzden satır ancak öğrenilen konuşma yerinin altındaysa ilk
    /// okunuşundan görev sayılır; yer öğrenilene dek satır altyazıda kalır. Mac/iPhone (hear) ve Android (hear) aynı.
    /// </remarks>
    public void Hear(Reading reading, TextBox area)
    {
        if (reading.Lines.Where(line => line.Box is not null).MaxBy(line => line.Box!.Value.Bottom) is not { Box: { } low } last) return;
        var box = low.PlacedIn(area);
        if (!SceneText.IsCentered(box) || OpensObjective(last.Text)) return;
        if (SpeakerPrefix.Parse(last.Text) is null && !SubtitleStabilizer.EndsSentence(last.Text)) return;
        var text = TextMatch.Normalize(last.Text);
        if (!text.Contains(' ')) return;
        heard.RemoveAll(item => item.Text == text);
        heard.Add((text, box.Bottom));
        if (heard.Count > FloorCount) heard.RemoveRange(0, heard.Count - FloorCount);
    }

    /// <summary>
    /// Konuşmanın alt sınırı (karede); öğrenilmediyse null. En alttaki okumalar alınır; örnek çoğaldıkça bir-iki aykırı okuma
    /// (sonu nokta okunan görev kırıntısı) sayılmaz.
    /// </summary>
    internal double? SpeechFloor => heard.Count < FloorMinimum ? null
        : heard.Select(item => item.Bottom).OrderDescending().ElementAt(heard.Count >= FloorCount ? 2 : heard.Count >= 6 ? 1 : 0);

    /// <summary>Kutu (karede) konuşmanın bittiği yerin altında ve ortada: görev satırının yeri.</summary>
    internal bool IsObjectiveRow(TextBox box) =>
        SpeechFloor is { } floor && SceneText.IsCentered(box) && box.Top >= floor - (0.25 * (box.Bottom - box.Top));

    /// <summary>Kutunun yerinde duran, yeriyle görev sayılmış satır (Track.Early).</summary>
    private Track? LiveRow(TextBox box) =>
        IsObjectiveRow(box) ? tracks.FirstOrDefault(item => item.Early && SamePlace(box, item.Box)) : null;

    /// <summary>Satırın hemen üstünde (yarım satırdan az boşlukla) başka satır var: konuşmanın sarılan alt satırı olabilir.</summary>
    internal static bool IsWrapped(TextLine line, Reading reading) => line.Box is { } box && reading.Lines.Any(other =>
        other.Box is { } above && above.Top < box.Top
        && box.Top - above.Bottom < 0.5 * Math.Min(box.Bottom - box.Top, above.Bottom - above.Top)
        && Math.Min(box.Right, above.Right) > Math.Max(box.Left, above.Left));

    /// <summary>
    /// Görev satırı ortalıdır; renkli sözcüğü okunmayan yarım okunuşun kutusu yana kaçar ("Wait for", ardından renkli ad). Kutu
    /// ekranın ortasına göre iki yana eşitlenir: bölge satırın tamamını okur.
    /// </summary>
    internal static TextBox Widened(TextBox box)
    {
        var left = Math.Max(0, Math.Min(box.Left, 1 - box.Right));
        return new TextBox(left, box.Top, 1 - left, box.Bottom);
    }

    /// <summary>
    /// Yeriyle görev sayılan satırda ayrıca geçen görev fiilleri (GTA 6 günlüklerinden: "Land near the…", "Rob the bank"). Yer
    /// bilinmeden kullanılmaz; genel liste <see cref="ScreenTextKinds.ObjectiveVerbs"/>.
    /// </summary>
    private static readonly HashSet<string> RowVerbs =
    [
        "accompany", "buy", "change", "choose", "clear", "confront", "dance", "deal", "drop", "escort", "explore", "fly",
        "hold", "insert", "intimidate", "join", "keep", "knock", "land", "loot", "order", "place", "plant", "play", "put",
        "race", "ram", "recover", "regroup", "rob", "secure", "skim", "stash", "use", "walk",
    ];

    /// <summary>
    /// Satır görev gibi başlıyor: büyük harfle, görev fiiliyle; iki-on sözcük, küçük harf taşıyor; konuşan adı, cümle sonu ya da
    /// yarım cümle imi (, ; - :) yok. Yarım okunuş da ("Wait for", "Get in the") böyledir. Yalnız yeriyle birlikte
    /// (<see cref="IsObjectiveRow"/>) görev demektir.
    /// </summary>
    internal static bool OpensObjective(string raw)
    {
        var text = IconText.Plain(raw).Trim(' ', '•', '·', '-', '–', '—', '"', '“', '”', '‘', '’');
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(word => word.ToLowerInvariant()).ToList();
        if (words.Count is < 2 or > 10 || !char.IsUpper(text[0]) || !text.Any(char.IsLower) || text.Contains(':')
            || SubtitleStabilizer.EndsSentence(raw) || ",;-–—:'\"".Contains(raw.Trim()[^1])) return false;
        return IsVerb(words[0]) && !words.Skip(1).All(ScreenTextKinds.DirectionWords.Contains);
    }

    private static bool IsVerb(string word) => ScreenTextKinds.ObjectiveVerbs.Contains(word) || RowVerbs.Contains(word);

    /// <summary>Yeni okunuşun bilinen görev metnine göre durumu: aynısı ya da yarısı/bozuğu, daha tamı, başka görev.</summary>
    internal enum Relation { Known, Fuller, Other }

    /// <summary>Arkasından ad/yer bekleyen sözcükler: satır bunlarla bitiyorsa yarımdır ("Go to the").</summary>
    private static readonly HashSet<string> OpenWords =
        ["a", "an", "and", "at", "for", "from", "her", "his", "into", "near", "of", "the", "their", "to", "with", "your"];

    /// <summary>Okunuşun harflerinin bu kadarı öbür metinde karşılık buluyorsa aynı görevdir.</summary>
    internal const double RelationShare = 0.65;

    private static readonly HashSet<string> FoldedVerbs = [.. ScreenTextKinds.ObjectiveVerbs.Concat(RowVerbs).Select(Folded)];

    /// <summary>
    /// Metnin karşılaştırılan sözcükleri: OCR'ın karıştırdığı harfler eşitlenir (l/i/1, o/0); baştaki görev fiili,
    /// <see cref="OpenWords"/> ve üç harften kısa sözcükler sayılmaz.
    /// </summary>
    private static List<string> Content(List<string> words) =>
        [.. words.Where((word, index) => (index > 0 || !FoldedVerbs.Contains(Folded(word))) && word.Length >= 3 && !OpenWords.Contains(word))
            .Select(Folded)];

    private static string Folded(string word) =>
        string.Concat(word.Select(letter => letter is 'i' or '1' or '|' ? 'l' : letter == '0' ? 'o' : letter));

    private static List<string> Words(string text) =>
        [.. TextMatch.Normalize(IconText.Plain(text).Replace("'", "").Replace("’", "")).Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    /// <summary><paramref name="part"/>'ın sözcüklerinin (harf ağırlıklı) <paramref name="whole"/>'da karşılığı olan payı.</summary>
    private static double Share(List<string> part, List<string> whole)
    {
        var total = part.Sum(word => word.Length);
        if (total == 0) return 0;
        return (double)part.Where(word => whole.Any(other => other.StartsWith(word, StringComparison.Ordinal)
            || word.StartsWith(other, StringComparison.Ordinal) || TextMatch.IsSimilar(word, other, 0.6))).Sum(word => word.Length) / total;
    }

    internal static Relation RelationOf(string read, string known)
    {
        List<string> a = Words(read), b = Words(known);
        if (a.Count == 0 || b.Count == 0) return Relation.Other;
        // Sayı değişti ("Collect 2 packages" → "Collect 1 package") ya da fiil değişti: başka görev.
        var digits = a.Where(word => word.All(char.IsNumber)).ToList();
        var before = b.Where(word => word.All(char.IsNumber)).ToList();
        if (digits.Count > 0 && before.Count > 0 && !digits.SequenceEqual(before)) return Relation.Other;
        if (IsVerb(a[0]) && IsVerb(b[0]) && !TextMatch.IsSimilar(a[0], b[0], 0.6)) return Relation.Other;
        List<string> x = Content(a), y = Content(b);
        var longer = a.Sum(word => word.Length) >= b.Sum(word => word.Length) + 3;
        if (x.Count == 0) return y.Count == 0 && longer ? Relation.Fuller : Relation.Known;
        if (y.Count == 0) return Folded(a[0]) == Folded(b[0]) ? Relation.Fuller : Relation.Other;
        if (longer) return Share(y, x) >= RelationShare ? Relation.Fuller : Relation.Other;
        return Share(x, y) >= RelationShare ? Relation.Known : Relation.Other;
    }

    /// <summary>Yalnız fiilden ibaret yarım okunuş ("Wait for", "Wait for I", "Go to the").</summary>
    internal static bool IsBare(string text)
    {
        var all = Words(text).Where(word => word.Length >= 2 && Folded(word).Any(letter => letter != 'l')).ToList();
        return all.Count >= 2 && IsVerb(all[0]) && OpenWords.Contains(all[^1]) && Content(all).Count == 0;
    }

    /// <summary>
    /// Görev biçimli ve fiilden sonra adı/yeri okunmuş satır. Görev kutusunda kısa olsa da ("Find Mia", "Go to Cal": sekiz
    /// harften az) gürültü sayılmaz: altyazıdan ayrıldığı için başka yerde de görünmezdi. Mac/iPhone ve Android aynı.
    /// </summary>
    internal static bool IsNamed(string text) => OpensObjective(text) && Content(Words(text)).Count > 0;

    /// <summary>
    /// Görev kutusu yeni okunuşla güncellensin mi. <paramref name="shown"/>: kutuda çevirisi duran okunuş (sadeleştirilmiş
    /// olabilir; kutu boşsa boş metin), <paramref name="read"/>: yeni okunuş (okunduğu gibi). Yalnız fiilden ibaret yarım
    /// okunuş gösterilmez; görev gösterilirken onun yarım ya da başka harflerle okunuşu kutuyu değiştirmez (yeniden çeviri
    /// istenmez), daha tam okunuşu bir kez günceller. Yerine gelen başka görev gösterilir; görevin yerinde okunan başka
    /// kırıntı gösterilmez. Mac/iPhone (updates) ve Android (updates) aynı.
    /// </summary>
    public static bool Updates(string shown, string read)
    {
        if (IsBare(read)) return false;
        var before = Words(shown);
        if (before.Count < 2 || !IsVerb(before[0])) return true;
        var relation = RelationOf(read, shown);
        if (relation != Relation.Other) return relation == Relation.Fuller;
        var words = Words(read);
        return char.IsUpper(IconText.Plain(read).FirstOrDefault(char.IsLetter)) && words.Count >= 2 && Content(words).Count > 0;
    }

    public void Reset()
    {
        heard.Clear();
        tracks.Clear();
        known.Clear();
        Region = null;
        Clearance = null;
        Dropped = [];
    }

    /// <summary>İki kutu satır boyunun çeyreğinden az oynamış mı.</summary>
    internal static bool Near(TextBox a, TextBox b)
    {
        var tolerance = 0.25 * Math.Min(a.Bottom - a.Top, b.Bottom - b.Top);
        return Math.Abs(a.Top - b.Top) <= tolerance && Math.Abs(a.Bottom - b.Bottom) <= tolerance
            && Math.Abs(a.Left - b.Left) <= tolerance * 2 && Math.Abs(a.Right - b.Right) <= tolerance * 2;
    }

    private static bool Within(CropRegion a, CropRegion b, double tolerance) =>
        Math.Abs(a.Top - b.Top) <= tolerance && Math.Abs(a.Bottom - b.Bottom) <= tolerance
        && Math.Abs(a.Left - b.Left) <= tolerance * 2 && Math.Abs(a.Right - b.Right) <= tolerance * 2;
}
