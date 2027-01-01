// SPDX-License-Identifier: AGPL-3.0-only

namespace CouchSubs.Core;

/// <summary>
/// Açık telefonun yerindeki sahnenin kaba görünüşü: telefonun gövdesini kaplayan 8×3 bloğun ortalama tonları. El titreyen
/// telefonda (#1385 CS-3XU7G3, CS-J2BUG2; Android beta.126) sıkı arama 30 sn'de 88 aramanın yalnız 13–37'sinde buluyor
/// ("kasa kenarı düz değil", "hoparlör yarığı yok"), iz benzerliği %0–55, telefon 1,0–1,1 sn'de kapanıp 0,7–8 sn'de yeniden
/// açılıyordu; her kapanışta TV'deki telefon kutusu siliniyordu. Kaba bloklar birkaç piksellik kaymadan etkilenmez: sahne
/// aynı kaldıkça telefon <see cref="GamePhoneTracker.SteadyGraceMs"/>'e dek tutulur. Telefon indirilince yerinde oyunun
/// sahnesi kalır, blokların parlaklığı ya da deseni değişir (<see cref="Same"/> tutmaz), telefon her zamanki sürede kapanır ve
/// TV kutusu beklemeden kalkar. Mac/iPhone (PhoneScene.swift) ve Android (PhoneScene.kt) aynı örnekler ve eşikler.
/// </summary>
internal static class PhoneScene
{
    /// <summary>Blokların telefonun ekseni boyunca (0: hoparlör yarığı, 1: alt çentik) sınırları.</summary>
    internal static readonly double[] Along = [0.0, 0.125, 0.25, 0.375, 0.5, 0.625, 0.75, 0.875, 1.0];
    /// <summary>Blokların eksene dik (boyun oranı) sınırları: telefonun gövdesi.</summary>
    internal static readonly double[] Across = [-0.24, -0.08, 0.08, 0.24];
    /// <summary>Her bloğun içinde bir yönde örnek sayısı (3×3).</summary>
    internal const int Steps = 3;
    /// <summary>Ortalama ton (0–255) en çok bu kadar değişebilir.</summary>
    internal const double MaxToneShift = 28.0;
    /// <summary>Blok desenlerinin ilintisi (-1…1) en az bu olmalı (iki desenin de sapması <see cref="FlatSpread"/>'den büyükse).</summary>
    internal const double MinCorrelation = 0.45;
    /// <summary>Blokların sapması (ton) bundan azsa desen düz sayılır: yalnız ortalamaya bakılır.</summary>
    internal const double FlatSpread = 6.0;
    /// <summary>İki desenin sapması en çok bu oranda farklı olabilir (düz telefon ekranının yerinde kalabalık sahne).</summary>
    internal const double MaxSpreadRatio = 2.0;

    /// <summary>
    /// <paramref name="pose"/>'taki (görüntüye göre 0..1) telefonun blok ortalamaları (0–255); <paramref name="raw"/> 400×225
    /// ızgaranın ham tonu (dört noktanın tonu × 256).
    /// </summary>
    internal static double[]? Measure(GamePhoneGeometry.Pose pose, int[] raw)
    {
        double topX = pose.TopX * 400, topY = pose.TopY * 225;
        double axisX = (pose.BottomX - pose.TopX) * 400, h = (pose.BottomY - pose.TopY) * 225;
        if (!double.IsFinite(topX) || !double.IsFinite(topY) || !double.IsFinite(axisX) || !double.IsFinite(h) || h <= 20) return null;
        var output = new double[(Along.Length - 1) * (Across.Length - 1)];
        var k = 0;
        for (var i = 0; i < Along.Length - 1; i++)
        {
            for (var j = 0; j < Across.Length - 1; j++)
            {
                long sum = 0;
                for (var a = 0; a < Steps; a++)
                {
                    var t = Along[i] + (a + 0.5) / Steps * (Along[i + 1] - Along[i]);
                    for (var b = 0; b < Steps; b++)
                    {
                        var r = Across[j] + (b + 0.5) / Steps * (Across[j + 1] - Across[j]);
                        var x = (int)Math.Round(topX + t * axisX + r * h);
                        var y = (int)Math.Round(topY + t * h - r * axisX);
                        sum += raw[Math.Clamp(y, 0, 224) * 400 + Math.Clamp(x, 0, 399)];
                    }
                }
                output[k++] = (double)sum / (Steps * Steps) / 1024;
            }
        }
        return output;
    }

    /// <summary>
    /// Son gerçek gözlemdeki sahne (<paramref name="recorded"/>) son yerde hâlâ aynı mı: ortalama ton
    /// <see cref="MaxToneShift"/>'ten az değişmiş ve desen (iki taraf da düz değilse) en az <see cref="MinCorrelation"/> ilintili.
    /// </summary>
    internal static bool Same(double[] recorded, double[] current) => Compare(recorded, current) != Likeness.Different;

    /// <summary>
    /// Desenin ilintisi en az bu ise sahne kuşkusuz aynıdır: telefon indirilince yerinde kalan sahnenin ilintisi en çok 0,66,
    /// elde duran telefonun (sayfası değişmedikçe) ortancası 0,77–0,86 (#1616 videoları; #1862).
    /// </summary>
    internal const double CertainCorrelation = 0.85;

    /// <summary>Son gerçek gözlemdeki sahneyle benzerlik.</summary>
    internal enum Likeness { Different, Same, Certain }

    /// <summary><see cref="Same"/>; desen <see cref="CertainCorrelation"/> kadar ilintiliyse kuşkusuz aynı (düz desen kuşkusuz sayılmaz).</summary>
    internal static Likeness Compare(double[] recorded, double[] current)
    {
        if (recorded.Length != current.Length || recorded.Length == 0) return Likeness.Different;
        double n = recorded.Length;
        double ma = recorded.Sum() / n, mb = current.Sum() / n;
        if (Math.Abs(ma - mb) > MaxToneShift) return Likeness.Different;
        double sab = 0, saa = 0, sbb = 0;
        for (var i = 0; i < recorded.Length; i++)
        {
            double a = recorded[i] - ma, b = current[i] - mb;
            sab += a * b;
            saa += a * a;
            sbb += b * b;
        }
        double sa = Math.Sqrt(saa / n), sb = Math.Sqrt(sbb / n);
        if (sa < FlatSpread && sb < FlatSpread) return Likeness.Same;
        if (sa < FlatSpread || sb < FlatSpread || Math.Max(sa, sb) > MaxSpreadRatio * Math.Min(sa, sb)) return Likeness.Different;
        var correlation = sab / Math.Sqrt(saa * sbb);
        return correlation >= CertainCorrelation ? Likeness.Certain : correlation >= MinCorrelation ? Likeness.Same : Likeness.Different;
    }

    /// <summary>İki desenin ilintisi (-1…1; günlük için). Desenlerden biri düzse 0.</summary>
    internal static double Correlation(double[] recorded, double[] current)
    {
        if (recorded.Length != current.Length || recorded.Length == 0) return 0;
        double ma = recorded.Average(), mb = current.Average(), sab = 0, saa = 0, sbb = 0;
        for (var i = 0; i < recorded.Length; i++)
        {
            double a = recorded[i] - ma, b = current[i] - mb;
            sab += a * b;
            saa += a * a;
            sbb += b * b;
        }
        return saa > 0 && sbb > 0 ? sab / Math.Sqrt(saa * sbb) : 0;
    }
}
