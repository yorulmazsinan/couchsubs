// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CouchSubs.Core;

/// <summary>
/// Bu bilgisayarın Wi-Fi bağlantısının günlük satırı: "Wi-Fi: 2,4 GHz (kanal 1), sinyal %87, 144 Mbps".
///
/// CS-FP6D4M: telefonun Wi-Fi'ı görüntü akarken 1-2 dakikada bir kopuyordu; sinyali çok iyiydi ama 2,4 GHz ağındaydı ve bant
/// günlükte görünmüyordu. Mac <c>WifiLink.swift</c> ve Android <c>WifiLink.kt</c> aynı biçimi yazar (Windows sinyali yüzde verir).
/// </summary>
public static partial class WifiLink
{
    public static string Line(string ghz, int? channel, string? signal, int? mbps) => string.Join(", ", new[]
    {
        $"Wi-Fi: {ghz} GHz" + (channel is { } number ? $" (kanal {number})" : ""),
        signal is null ? null : $"sinyal {signal}",
        mbps is > 0 ? $"{mbps} Mbps" : null,
    }.OfType<string>());

    /// <summary>"netsh wlan show interfaces" çıktısındaki kanal; kablolu ya da okunamazsa null.</summary>
    public static int? Channel(string output) =>
        ChannelLine().Match(output) is { Success: true } match && int.TryParse(match.Groups[1].Value, out var number) ? number : null;

    /// <summary>"netsh wlan show interfaces" çıktısından günlük satırı; Wi-Fi'da değilse null. Ağın adı yazılmaz.</summary>
    public static string? Parse(string output)
    {
        if (Channel(output) is not { } channel) return null;
        // 6 GHz kanalları 1'den başlar: bant satırı varsa (Windows 11) ondan, yoksa kanaldan.
        var band = BandLine().Match(output) is { Success: true } match ? match.Groups[1].Value.Replace('.', ',') : channel > 14 ? "5" : "2,4";
        var signal = SignalLine().Match(output) is { Success: true } found ? $"%{found.Groups["value"].Value}" : null;
        var rate = RateLine().Match(output) is { Success: true } speed && int.TryParse(speed.Groups[1].Value, out var mbps) ? mbps : (int?)null;
        return Line(band, channel, signal, rate);
    }

    /// <summary>"netsh wlan show interfaces" çıktısı; çalıştırılamazsa null.</summary>
    public static async Task<string?> ReadAsync()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var process = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            });
            if (process is null) return null;
            var output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            await process.WaitForExitAsync().ConfigureAwait(false);
            return output;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    // "Channel : 36" (Türkçe Windows'ta "Kanal : 36").
    [GeneratedRegex(@"^\s*(?:Channel|Kanal)\s*:\s*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChannelLine();

    // Değerin kendisinden tanınır; satır adı Windows'un diline göre değişir ("Band : 5 GHz", "Signal : 87%", "Sinyal : %87").
    [GeneratedRegex(@":\s*(2[.,]4|5|6)\s*GHz", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BandLine();

    [GeneratedRegex(@":\s*(?:%\s*(?<value>\d{1,3})|(?<value>\d{1,3})\s*%)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SignalLine();

    // "Receive rate (Mbps) : 144" / "Alma hızı (Mbps) : 144,4".
    [GeneratedRegex(@"\(Mbps\)\s*:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RateLine();
}
