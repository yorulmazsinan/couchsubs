// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// Kaydırılan okuma panelinin üst ya da alt kenarında solan satır (#1385, GTA 6 kitabının "SHOW TEXT" paneli): panel yazıyı
/// kenarda saydamlaştırıp kesiyor, satırın yalnız alt ya da üst yarısı görünüyor. Yazı tanıma onu bozuk okuyor ("arter
/// all.", "cha"), okunan parça tek başına çevrilip panelin kenarına çiziliyordu. Satır kaydırılıp bütünüyle görününce okunur.
/// Soluk satır: sol kenarları hizalı en az <see cref="Column"/> uzun satırın hepsinin üstünde ya da altında, onların sütununda
/// ve komşusuna yakın (kendi sol kenarına bakılmaz: soluk satırın başı okunmayabiliyor); harflerinin kontrastı o
/// satırlarınkinin en çok <see cref="Faint"/> katı ve kenardan içeri doğru artıyor (kenardaki üçte biri en çok
/// <see cref="Ramp"/> katı). Paragrafın altındaki düz gri not (kontrastı her yerinde aynı) kalır. Mac/iPhone
/// (FadedEdge.swift) ve Android (FadedEdge.kt) aynı.
/// </summary>
internal static class FadedEdge
{
    internal const int Column = 3;
    internal const int LongWords = 5;
    internal const double Left = 0.5;
    /// <summary>Soluk satır ile komşusu arasında en çok bu kadar satır boyu (paragraf arası boş satır dahil).</summary>
    internal const double Gap = 3.5;
    internal const double Faint = 0.6;
    internal const double Ramp = 0.75;
    internal const int SamplesX = 160;
    internal const int SamplesY = 9;

    /// <summary>
    /// Soluk satırların sıraları. <paramref name="aspect"/>: alanın en/boy oranı; <paramref name="contrast"/>: alana oranlı
    /// kutunun <see cref="SamplesY"/> yatay diliminde harflerin zeminden en büyük farkı (yalnız aday satır varsa sorulur).
    /// </summary>
    internal static HashSet<int> Lines(IReadOnlyList<TextLine> lines, double aspect, Func<TextBox, IReadOnlyList<int>> contrast)
    {
        var result = new HashSet<int>();
        if (LongColumn(lines, aspect) is not { } column) return result;
        TextBox first = column[0], last = column[^1];
        var height = column.Select(box => box.Bottom - box.Top).Order().ElementAt(column.Count / 2);
        var right = column.Max(box => box.Right);
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Box is not { } box || (first.Left - box.Left) * aspect > Left * height || box.Left >= right) continue;
            var above = box.Bottom <= first.Top + 0.25 * height && first.Top - box.Bottom <= Gap * height;
            var below = box.Top >= last.Bottom - 0.25 * height && box.Top - last.Bottom <= Gap * height;
            if (!above && !below) continue;
            var own = contrast(box);
            var near = (above ? column.Take(Column) : column.TakeLast(Column)).Select(b => contrast(b).DefaultIfEmpty(0).Max()).Order().ToList();
            var edge = (above ? own.Take(SamplesY / 3) : own.TakeLast(SamplesY / 3)).DefaultIfEmpty(0).Max();
            var peak = own.DefaultIfEmpty(0).Max();
            if (peak <= Faint * near[near.Count / 2] && edge <= Ramp * peak) result.Add(i);
        }
        return result;
    }

    /// <summary>Uzun satırların en kalabalık hizalı sütunu, yukarıdan aşağı; <see cref="Column"/> satırdan azsa null.</summary>
    internal static List<TextBox>? LongColumn(IReadOnlyList<TextLine> lines, double aspect)
    {
        var boxes = lines.Where(line => line.Box is not null && line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= LongWords)
            .Select(line => line.Box!.Value).ToList();
        List<TextBox>? best = null;
        foreach (var box in boxes)
        {
            var column = boxes.Where(other => Math.Abs(other.Left - box.Left) * aspect <= Left * (box.Bottom - box.Top)).ToList();
            if (best is null || column.Count > best.Count) best = column;
        }
        return best is null || best.Count < Column ? null : [.. best.OrderBy(box => box.Top)];
    }

    /// <summary>
    /// Kutunun dilimlerindeki kontrast (<paramref name="luma"/>: görüntünün parlaklığı): dilimin en parlak noktası ile kutunun
    /// ortancası (zemin) arasındaki fark.
    /// </summary>
    internal static IReadOnlyList<int> Rows(TextBox box, int width, int height, Func<int, int, int> luma)
    {
        if (width <= 0 || height <= 0 || box.Right <= box.Left || box.Bottom <= box.Top) return [];
        var all = new List<int>(SamplesX * SamplesY);
        var peaks = new int[SamplesY];
        for (var r = 0; r < SamplesY; r++)
        {
            var y = Math.Clamp((int)((box.Top + (r + 0.5) * (box.Bottom - box.Top) / SamplesY) * height), 0, height - 1);
            for (var c = 0; c < SamplesX; c++)
            {
                var x = Math.Clamp((int)((box.Left + (c + 0.5) * (box.Right - box.Left) / SamplesX) * width), 0, width - 1);
                var value = luma(x, y);
                peaks[r] = Math.Max(peaks[r], value);
                all.Add(value);
            }
        }
        all.Sort();
        return [.. peaks.Select(peak => Math.Max(0, peak - all[all.Count / 2]))];
    }

    /// <summary>Okunan alanın görüntüsünden (kutular ona oranla).</summary>
    internal static Func<TextBox, IReadOnlyList<int>> Sampler(Frame frame) => box =>
        frame.IsConsistent ? Rows(box, frame.Width, frame.Height, (x, y) => InkTone.Brightness(frame, x, y)) : [];
}
