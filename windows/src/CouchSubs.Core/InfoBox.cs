// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// GTA 6'nın sol kenardaki bilgi ve ipucu kutusu (#1897, Android beta.135, PS5: dükkâna girince çıkan "Dirt Merchants offers
/// exclusive builds…", "Specialty garages ☆ will be marked…"). Koyu, yarı saydam lacivert kutu hep aynı yerde başlar: sol üst
/// köşesi x 0,0167, y 0,2667; boyu satır sayısına (1-6), eni yazıya göre değişir (gerçek karelerde ve bir saatlik oyun
/// kaydında 34 ayrı kutuda aynı). Oyunun hazır "Help" alanı (y 0,02-0,28) kutunun yalnız üst kenarına değiyor; kutuyu otomatik
/// bulucu buluyor ama dükkânın tabelalarıyla birlikte menü sanıyor, alanlar kutuyu ortasından kesiyor, kesik satırlar
/// atılıyordu ("yazı okunmadı, menü (okunan 3: kenar 3; atılan: «They s-», «offer»)").
/// <para>
/// Kutu kareden, köşesi, düz zemini, dört kenarı ve içindeki açık yazıyla tanınır (<see cref="Find(Frame)"/>; oyuna bakılmaz,
/// köşe çizgisi ve satır adımı yeter: 77 gerçek karede ve 290 başka görüntüde yanlış bulma yok). Bulunan kutu kendi alanıdır
/// (<see cref="AreaId"/>): bütün paragraf kutunun içinde tek seferde çevrilir (<see cref="Lines"/>, <see cref="RegionWatcher"/>),
/// türü yardımdır (<see cref="ScreenTextKind.Help"/>). Mac/iPhone (InfoBox.swift) ve Android (InfoBox.kt) aynı; ortak deneme
/// dosyası fixtures/info-box.json.
/// </para>
/// </summary>
public static class InfoBox
{
    /// <summary>Bulunan kutunun ek alan kimliği ("auto-" önekli: ekran kilidine girer) ve günlükteki adı.</summary>
    public const string AreaId = "auto-box";
    public const string AreaName = "Info box";

    public static bool IsBox(string id) => id == AreaId;

    /// <summary>Günlük satırları (kutu belirince ve kalkınca bir kez).</summary>
    internal static string FoundLine(CropRegion r) =>
        "bilgi kutusu bulundu: " + string.Join(' ', new[] { r.Left, r.Top, r.Right, r.Bottom }.Select(value => $"%{Round(value * 100)}"));
    internal const string GoneLine = "bilgi kutusu kalktı";

    /// <summary>Sol üst köşe (karenin enine ve boyuna oranla), tek satırlık kutunun boyu ve satır adımı (boya oranla).</summary>
    private const double Left = 0.01667;
    private const double Top = 0.2667;
    private const double OneLine = 0.0448;
    internal const double Pitch = 0.0286;
    private const int MaxLines = 6;

    /// <summary>Kutunun en az ve en çok eni (kareye oranla).</summary>
    private const double MinWidth = 0.07;
    private const double MaxRight = 0.36;

    /// <summary>Zemin: en çok bu parlaklık; bir satırın/sütunun noktaları ortancaya bu kadar yakın.</summary>
    private const int Darkest = 100;
    private const int Tolerance = 14;
    private const int Smooth = 10;

    /// <summary>Kenarda içerisi dışarıdan ya da çizgiden en az bu kadar ayrılır.</summary>
    private const int EdgeStep = 5;

    /// <summary>Karede bilgi kutusunun yeri (kareye oranla); yoksa null.</summary>
    internal static TextBox? Find(Frame frame)
    {
        var pixels = frame.Pixels;
        var stride = frame.Stride;
        return Find(frame.Width, frame.Height, (x, y) =>
        {
            var i = (y * stride) + (x * 4);
            return ((299 * pixels[i + 2]) + (587 * pixels[i + 1]) + (114 * pixels[i])) / 1000;
        });
    }

    /// <summary><paramref name="luma"/>: (x, y) noktasının parlaklığı (0-255).</summary>
    internal static TextBox? Find(int width, int height, Func<int, int, int> luma)
    {
        if (height < 480 || Corner(width, height, luma) is not { } corner) return null;
        var (x, t, ix, ground) = corner;
        double w = width, h = height;
        int d = Px(0.0028, height), p = Px(0.0048, height), g = Px(0.0032, height), step = Math.Max(1, height / 540);
        var stub = Span(ix, x + Round(MinWidth * w), step);
        // Satır sayısı: zemin sütunu kesintisiz, alt kenar en belirgin olan boy.
        int best = -1, b = -1;
        for (var n = 1; n <= MaxLines; n++)
        {
            var bottom = t + Round((OneLine + ((n - 1) * Pitch)) * h);
            if (bottom + g >= height) break;
            var rows = Span(t + p, bottom - p, step);
            if (Share(rows, y => Math.Abs(luma(ix, y) - ground) <= Tolerance) < 0.95) break;
            var strip = stub.Select(cx => luma(cx, bottom - g)).ToList();
            var middle = Median(strip);
            var flat = Share(strip, value => Math.Abs(value - middle) <= Smooth);
            var under = Edge(bottom, -1, stub, g, height, luma);
            var side = Share(rows, y =>
            {
                var inner = luma(ix, y);
                return Math.Max(Math.Abs(luma(x, y) - inner), Math.Abs(luma(Math.Max(0, x - d), y) - inner)) >= 8;
            });
            var score = Round(under * 100);
            if (flat >= 0.6 && under >= 0.8 && side >= 0.7 && score > best) (best, b) = (score, bottom);
        }
        if (b < 0) return null;
        // Sağ kenar: yazının üstündeki ve altındaki boş şerit nereye kadar düz sürüyor.
        var limit = (int)(MaxRight * w);
        int Walk(int y)
        {
            double level = ground;
            int reach = x, misses = 0;
            for (var cx = ix; cx < limit; cx += step)
            {
                var value = (luma(cx, y - 1) + luma(cx, y) + luma(cx, y + 1)) / 3.0;
                if (Math.Abs(value - level) <= Smooth)
                {
                    level += (value - level) * 0.2;
                    reach = cx;
                    misses = 0;
                }
                else if (++misses > 3) break;
            }
            return reach;
        }
        int upper = Walk(t + p), lower = Walk(b - g);
        var narrowest = MinWidth * w;
        var r = Math.Min(upper, lower) - x >= narrowest ? Math.Min(upper, lower) : Math.Max(upper, lower);
        if (r - x < narrowest) return null;
        var ys = Span(t + p, b - p, step);
        // Şerit kutunun dışında da düz sürebilir (karanlık sahne): içerideki ilk dik kenar çizgisi kutunun sağıdır.
        for (int cx = x + (int)narrowest, last = Math.Min(r, width - d - 2); cx <= last; cx++)
        {
            var here = ys.Select(y => luma(cx, y)).ToList();
            var before = ys.Select(y => luma(cx - d, y)).ToList();
            int m = Median(here), n = Median(before);
            if (Share(here, value => Math.Abs(value - m) <= Tolerance) < 0.9 || Share(before, value => Math.Abs(value - n) <= Tolerance) < 0.9) continue;
            var steps = here.Zip(before, (inner, outer) => inner - outer).ToList();
            if (Math.Max(Share(steps, value => value >= EdgeStep), Share(steps, value => -value >= EdgeStep)) < 0.8) continue;
            r = cx;
            break;
        }
        // İçerik: koyu zeminde açık yazı; sol iç boşluk temiz.
        int ink = 0, mid = 0, count = 0, clear = 0, margin = 0;
        var marginEnd = x + Px(0.0125, height);
        foreach (var y in ys)
            for (var cx = ix; cx < r; cx += step)
            {
                var value = luma(cx, y);
                count++;
                if (value >= ground + 90) ink++;
                else if (value >= ground + 60) mid++;
                if (cx >= marginEnd) continue;
                margin++;
                if (Math.Abs(value - ground) <= Tolerance) clear++;
            }
        if (count == 0 || margin == 0) return null;
        var inked = (double)ink / count;
        if (inked is < 0.03 or > 0.4 || (double)mid / count > 0.12 || (double)clear / margin < 0.9) return null;
        return new TextBox(x / w, t / h, (r + 1) / w, (b + 1) / h);
    }

    /// <summary>Kutunun köşesi: koyu zemin ve üst kenar (ucuz ön denetim; çoğu karede burada biter).</summary>
    private static (int X, int Top, int Inside, int Ground)? Corner(int width, int height, Func<int, int, int> luma)
    {
        int x = Round(Left * width), t = Round(Top * height), p = Px(0.0048, height), step = Math.Max(1, height / 540);
        var ix = x + Px(0.0065, height);
        var ground = Median([.. Span(t + p, t + Px(OneLine, height) - p, step).Select(y => luma(ix, y))]);
        if (ground > Darkest) return null;
        var stub = Span(ix, x + Round(MinWidth * width), step);
        return Edge(t, 1, stub, p, height, luma) >= 0.8 ? (x, t, ix, ground) : null;
    }

    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    /// <summary>Boya oranla verilen uzunluk piksel olarak, en az 1.</summary>
    private static int Px(double share, int height) => Math.Max(1, Round(share * height));

    private static List<int> Span(int from, int to, int step)
    {
        var values = new List<int>();
        for (var value = from; value < to; value += step) values.Add(value);
        return values;
    }

    /// <summary><paramref name="y"/>'deki yatay kenar: içerisi (<paramref name="inward"/> yönünde <paramref name="depth"/> ötede) kenardaki çizgiden ya da dışarıdan ayrılan nokta payı.</summary>
    private static double Edge(int y, int inward, List<int> xs, int depth, int height, Func<int, int, int> luma)
    {
        var q = Px(0.002, height);
        var outer = y - (inward * (Px(0.0028, height) + q));
        return Share(xs, x =>
        {
            var inner = luma(x, y + (inward * depth));
            if (Math.Abs(luma(x, outer) - inner) >= EdgeStep) return true;
            for (var k = -q; k <= q; k++)
                if (Math.Abs(luma(x, y + k) - inner) >= EdgeStep) return true;
            return false;
        });
    }

    private static double Share(List<int> items, Func<int, bool> matches) =>
        items.Count == 0 ? 0 : (double)items.Count(matches) / items.Count;

    private static int Median(List<int> values)
    {
        if (values.Count == 0) return 255;
        var sorted = values.Order().ToList();
        return (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
    }

    /// <summary>
    /// Kutunun izi: art arda iki örnekte aynı yerde bulununca açılır, <see cref="HoldMs"/> görülmeyince kapanır. Açık kutunun
    /// yeri ancak iki örnekte aynı yeni ölçümle değişir (oynayan sahnede sağ kenar tek örnekte geniş ölçülebiliyor).
    /// </summary>
    internal sealed class Track
    {
        public const int HoldMs = 700;
        private const double Near = 0.006;
        private TextBox? pending;

        /// <summary>Kutunun son görüldüğü an (<see cref="Next"/>'in zamanı).</summary>
        public long SeenAt { get; private set; }

        public TextBox? Box { get; private set; }

        public TextBox? Next(TextBox? seen, long now)
        {
            if (seen is not { } found)
            {
                pending = null;
                if (Box is not null && (now - SeenAt >= HoldMs || now < SeenAt)) Box = null;
                return Box;
            }
            if (Box is { } open && Same(open, found))
            {
                SeenAt = now;
                pending = null;
                return Box;
            }
            if (pending is { } last && Same(last, found))
            {
                Box = found with { Right = Math.Min(last.Right, found.Right) };
                pending = null;
                SeenAt = now;
            }
            else
            {
                pending = found;
                // Boyu aynı, yalnız sağ kenarı başka ölçülen kutu yerinde duruyor.
                if (Box is { } kept && Math.Abs(kept.Bottom - found.Bottom) <= Near) SeenAt = now;
            }
            return Box;
        }

        public void Reset() => (Box, pending) = (null, null);

        private static bool Same(TextBox a, TextBox b) => Math.Abs(a.Right - b.Right) <= Near && Math.Abs(a.Bottom - b.Bottom) <= Near;
    }

    /// <summary>Kutu varken onunla kesişen hazır alan ("Help") o turda okunmaz: kutunun üst satırını kesik okuyordu.</summary>
    internal static IReadOnlyList<WatchedArea> First(IReadOnlyList<WatchedArea> areas)
    {
        if (areas.FirstOrDefault(area => IsBox(area.Id))?.Region is not { } box) return areas;
        return [.. areas.Where(area => area.Id is not (GameAreaPresets.HelpId or GameAreaPresets.PhoneId)
            || Math.Min(area.Region.Right, box.Right) <= Math.Max(area.Region.Left, box.Left)
            || Math.Min(area.Region.Bottom, box.Bottom) <= Math.Max(area.Region.Top, box.Top))];
    }

    /// <summary>
    /// Kutu ekrandayken menü dışındaki otomatik alanın okumasından (satır kutuları <paramref name="region"/>'a oranla)
    /// atılanlar: kutunun satırları (kutuyu kendi alanı okur) ve tabelalar. Kutu varken oyun sürüyor: arayüz sözlüğünde
    /// olmayan, küçük harfsiz satır dükkânın tabelası ya da ürün etiketidir ("LUBRICANTS", "ZENITH", "COOLANT"). Sağ alttaki
    /// tuş çubuğunun yeri (<see cref="PromptLeft"/>, <see cref="PromptTop"/>) ve bilinen komutlar ("RECENTER L3") kalır.
    /// </summary>
    internal static Reading Outside(Reading reading, CropRegion region, CropRegion? shown)
    {
        if (shown is not { } box) return reading;
        var kept = reading.Lines.Where(line =>
        {
            if (line.Box is { } own)
            {
                var x = region.Left + ((own.Left + own.Right) / 2 * (region.Right - region.Left));
                var y = region.Top + ((own.Top + own.Bottom) / 2 * (region.Bottom - region.Top));
                if (x >= box.Left && x <= box.Right && y >= box.Top && y <= box.Bottom) return false;
                if (x >= PromptLeft && y >= PromptTop) return true;
            }
            var plain = IconText.Plain(line.Text);
            return !plain.Any(char.IsLetter) || plain.Any(char.IsLower) || ScreenTextKinds.IsButtonBarLine(line.Text)
                || UiCommands.TranslateLabelLoosely(plain) is not null;
        }).ToList();
        return kept.Count == reading.Lines.Count ? reading : new Reading(kept);
    }
    private const double PromptLeft = 0.6;
    private const double PromptTop = 0.75;

    /// <summary>
    /// Kutudan okunan satırlar: aynı sıradaki parçalar soldan sağa birleşir (kalın ilk sözcükler ya da simge satırı
    /// bölebiliyor); sırada <see cref="FarGap"/>'ten uzakta kalan parça kutunun dışındaki sahne yazısıdır, atılır. Cümlenin
    /// içindeki, başındaki ve sonundaki oyun simgesi (garaj yıldızı, motosiklet, kumanda tuşu) resmiyle korunur
    /// (<see cref="ButtonIcons.Marker"/>): yazı tanıma simgeyi "I", "1", "•" okuyor ya da yerini boş bırakıyor, harf çeviriye
    /// girip anlamsız kalıyordu.
    /// </summary>
    /// <param name="frame">Okunan alanın (kutunun) görüntüsü; <paramref name="region"/> alanın karedeki yeri.</param>
    internal static IReadOnlyList<TextLine> Lines(Reading reading, Frame? frame, CropRegion region)
    {
        var marked = reading.WithButtonIcons().Lines;
        if (marked.Any(line => line.Box is null)) return marked;
        // Satır adımı alanın enine oranla (kare 16:9).
        var unit = Pitch * 9 / 16 / Math.Max(1e-9, region.Right - region.Left);
        var rows = new List<List<TextLine>>();
        foreach (var line in marked.OrderBy(line => line.Box!.Value.Top))
        {
            var box = line.Box!.Value;
            var row = rows.FirstOrDefault(row =>
            {
                var other = row[0].Box!.Value;
                return Math.Min(other.Bottom, box.Bottom) - Math.Max(other.Top, box.Top)
                    >= 0.5 * Math.Min(other.Bottom - other.Top, box.Bottom - box.Top);
            });
            if (row is null) rows.Add([line]);
            else row.Add(line);
        }
        var lines = new List<TextLine>();
        foreach (var row in rows)
        {
            TextLine? joined = null;
            foreach (var line in row.OrderBy(line => line.Box!.Value.Left))
            {
                var box = line.Box!.Value;
                if (box.Left - (joined?.Box?.Right ?? (TextMargin * unit)) > FarGap * unit) break;
                if (joined is not { } all)
                {
                    joined = line;
                    continue;
                }
                IReadOnlyList<IconSlot> slots = [.. all.Icons ?? [], .. line.Icons ?? []];
                double[] sure = [.. new[] { all.Confidence, line.Confidence }.Where(value => value.HasValue).Select(value => value!.Value)];
                joined = new TextLine(all.Text + " " + line.Text, all.Box!.Value.Union(box), sure.Length == 0 ? null : sure.Min(),
                    all.Words is { } words && line.Words is { } more ? [.. words, .. more] : null, slots.Count == 0 ? null : slots);
            }
            if (joined is null) continue;
            if (frame is not null) joined = WithIcons(joined, frame, unit, Pitch / Math.Max(1e-9, region.Bottom - region.Top) * frame.Height);
            if (joined.Icons is { Count: > 0 } || joined.Text.Any(char.IsLetterOrDigit)) lines.Add(joined);
        }
        return lines;
    }

    /// <summary>Yazının kutudaki sol kenarı (kutunun solundan) ve sırada yan yana iki parçanın en çok aralığı; satır adımına oranla.</summary>
    private const double TextMargin = 0.55;
    private const double FarGap = 2.4;

    /// <summary>Kutunun kenar çizgisi simge aramasına girmez.</summary>
    private const double EdgeMargin = 0.3;

    /// <summary>İki sözcük arasında bu kadar (satır adımına oranla) boşluk varsa arada okunmamış simge aranır (olağan boşluk 0,26).</summary>
    private const double IconGap = 1.1;

    /// <summary>
    /// Simge şeklinin boyu (satır adımına oranla) ve en/boy oranı. Harf ya da rakam okunan yerde şekil büyük harften (0,6)
    /// uzun olmalı (<see cref="LetterMin"/>); boşlukta ve noktalama okunan yerde küçük simge de (kalp, yatak) olur (<see cref="IconMin"/>).
    /// </summary>
    private const double IconMin = 0.4;
    private const double LetterMin = 0.64;
    private const double IconMax = 1.25;
    private const double IconSlim = 0.6;
    private const double IconWide = 1.9;

    private static TextLine WithIcons(TextLine line, Frame frame, double unit, double pitchPx)
    {
        if (line.Box is not { } box || line.Words is not { Count: > 0 } words || line.Icons is { Count: > 0 } || pitchPx < 8) return line;
        var middle = (box.Top + box.Bottom) / 2;
        var reach = 0.62 * pitchPx / frame.Height;
        IconSlot? Slot(double left, double right, string text)
        {
            var place = new TextBox(Math.Max(0, left), Math.Max(0, middle - reach), Math.Min(1, right), Math.Min(1, middle + reach));
            if (place.Right <= place.Left || ButtonIcons.InkSize(frame, place) is not { } ink) return null;
            var ratio = (double)ink.Width / Math.Max(1, ink.Height);
            var least = text.Any(char.IsLetterOrDigit) ? LetterMin : IconMin;
            return ink.Height < least * pitchPx || ink.Height > IconMax * pitchPx || ratio is < IconSlim or > IconWide ? null : new IconSlot(place, text);
        }
        var tokens = new List<string>();
        var icons = new List<IconSlot>();
        void Add(IconSlot? icon, string trail = "")
        {
            if (icon is null) return;
            tokens.Add(ButtonIcons.Marker + trail);
            icons.Add(icon);
        }
        var start = TextMargin * unit;
        var end = words[^1].Box.Right;
        if (words[0].Box.Left - start >= 0.7 * unit) Add(Slot(start - (0.2 * unit), words[0].Box.Left - (0.08 * unit), ""));
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (i > 0 && word.Box.Left - words[i - 1].Box.Right >= IconGap * unit)
                Add(Slot(words[i - 1].Box.Right + (0.08 * unit), word.Box.Left - (0.08 * unit), ""));
            if (IsGlyph(word.Text))
            {
                var from = i > 0 ? words[i - 1].Box.Right + (0.08 * unit) : 0;
                var to = i + 1 < words.Count ? words[i + 1].Box.Left - (0.08 * unit) : 1;
                if (Slot(Math.Max(from, word.Box.Left - (0.7 * unit)), Math.Min(to, word.Box.Right + (0.7 * unit)), word.Text) is { } icon)
                {
                    Add(icon, word.Text[word.Text.TrimEnd(Trail).Length..]);
                    continue;
                }
            }
            tokens.Add(word.Text);
        }
        if (tokens[^1][0] != ButtonIcons.Marker) Add(Slot(end + (0.08 * unit), Math.Min(end + (1.6 * unit), 1 - (EdgeMargin * unit)), ""));
        if (icons.Count == 0) return line;
        var whole = icons.Aggregate(box, (all, icon) => all with { Left = Math.Min(all.Left, icon.Box.Left), Right = Math.Max(all.Right, icon.Box.Right) });
        return new TextLine(string.Join(' ', tokens), whole, line.Confidence, Icons: icons);
    }

    private static readonly char[] Trail = ['.', ',', ';', ':', '!', '?'];

    /// <summary>
    /// Simgenin okunuşu olabilecek parça: tek karakter ("I", "1", "•"; yazıdaki "&amp;", "+" gibi imler değil), iki rakam
    /// ("13": L3) ya da harfle rakamın/imin karıştığı en çok üç karakter ("1y", "(H"). Son sözü resmi söyler (<see cref="WithIcons"/>).
    /// </summary>
    internal static bool IsGlyph(string text)
    {
        var core = text.Trim(Trail);
        if (core.Length is 0 or > 3) return false;
        if (core.Length == 1) return !"&+-–—/=%$€£#@'\"".Contains(core[0]);
        if (core.All(char.IsDigit)) return core.Length == 2;
        return !core.All(char.IsLetter);
    }

    /// <summary>Kutunun bütün satırları tek grup: kalın başlangıç, kısa son satır ya da satır boyu oynaması paragrafı bölmez.</summary>
    internal static ScreenTranslation.Group Group(IReadOnlyList<TextLine> lines)
    {
        var boxes = lines.Where(line => line.Box is not null).Select(line => line.Box!.Value).ToList();
        var heights = boxes.Select(box => box.Bottom - box.Top).Order().ToList();
        var (texts, icons) = Paragraphs(lines);
        return new ScreenTranslation.Group(texts, boxes.Skip(1).Aggregate(boxes[0], (a, b) => a.Union(b)), heights[heights.Count / 2],
            icons.Any(list => list.Count > 0) ? icons : null) { Rows = ScreenTranslation.Rows(lines) };
    }

    /// <summary>
    /// Satırlar tek cümle akışıdır; yeni parça yalnız cümle bitince, simgeyle başlayan listede ("(R2) Accelerate" / "(L2)
    /// Brake and reverse") ve nokta yerine simgeyle biten cümleden sonra ("This is your house (ev) Brian lets you…") başlar.
    /// </summary>
    internal static (IReadOnlyList<string> Texts, IReadOnlyList<IReadOnlyList<IconSlot>> Icons) Paragraphs(IReadOnlyList<TextLine> lines)
    {
        var texts = new List<List<string>>();
        var icons = new List<List<IconSlot>>();
        static bool Upper(string token) => token != "I" && char.IsUpper(token[0]);
        static bool Icon(string token) => token[0] == ButtonIcons.Marker;
        foreach (var line in lines)
        {
            var tokens = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var slots = new Queue<IconSlot>(line.Icons ?? []);
            for (var i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                List<string> before = texts.Count > 0 ? texts[^1] : [];
                var listed = i == 0 && Icon(token) && tokens.Length > 1 && Upper(tokens[1]);
                var closed = i == 0 && SubtitleStabilizer.EndsSentence(string.Join(' ', before));
                var ended = before.Count >= 4 && Icon(before[^1]) && Upper(token);
                if (before.Count == 0 || listed || closed || ended)
                {
                    texts.Add([]);
                    icons.Add([]);
                }
                texts[^1].Add(token);
                if (Icon(token) && slots.TryDequeue(out var slot)) icons[^1].Add(slot);
            }
        }
        return ([.. texts.Select(list => string.Join(' ', list))], icons);
    }
}
