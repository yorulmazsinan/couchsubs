// SPDX-License-Identifier: AGPL-3.0-only

using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using CouchSubs.Core;

namespace CouchSubs.App.Services;

/// <summary>PS5 bulunamayınca kendiliğinden yapılan bir denetimin sonucu. Okunamayan şey "Bilinmiyor"dur (uydurma yok).</summary>
public enum CheckResult { Passed, Problem, Unknown }

/// <summary>
/// "PS5 Bulunamadı" ekranının denetimleri (tuval 04, METINLER.md › 04): aynı ağ, PS5'in aramaya yanıtı, Wi-Fi bandı ve VPN
/// bu bilgisayardan okunur. Uzaktan Oynatma ve dinlenme modunda internet PS5'in ayarıdır, buradan okunamaz: Bilinmiyor.
/// </summary>
public static partial class NetworkChecks
{
    public sealed record Results(CheckResult SameNetwork, CheckResult Ps5Responds, CheckResult RemotePlay, CheckResult RestModeInternet,
        CheckResult Wifi5Ghz, CheckResult VpnOff);

    public static async Task<Results> RunAsync(bool ps5Found)
    {
        var interfaces = Safe(NetworkInterface.GetAllNetworkInterfaces) ?? [];
        var up = interfaces.Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).ToList();
        var lan = up.Any(n => !IsVpn(n) && Safe(() => n.GetIPProperties().UnicastAddresses
            .Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a.Address.GetAddressBytes()))) == true);
        var vpn = up.Any(IsVpn);
        var band = await WifiBandAsync();
        return new Results(
            lan ? CheckResult.Passed : CheckResult.Problem,
            ps5Found ? CheckResult.Passed : CheckResult.Problem,
            CheckResult.Unknown,
            CheckResult.Unknown,
            band,
            vpn ? CheckResult.Problem : CheckResult.Passed);
    }

    private static bool IsPrivate(byte[] ip) =>
        ip[0] == 10 || (ip[0] == 172 && ip[1] >= 16 && ip[1] <= 31) || (ip[0] == 192 && ip[1] == 168);

    /// <summary>Açık VPN: PPP/tünel arabirimi ya da bilinen VPN sürücüleri (Teredo ve ISATAP sayılmaz).</summary>
    private static bool IsVpn(NetworkInterface adapter)
    {
        var text = $"{adapter.Name} {adapter.Description}";
        if (text.Contains("Teredo", StringComparison.OrdinalIgnoreCase) || text.Contains("ISATAP", StringComparison.OrdinalIgnoreCase)) return false;
        return adapter.NetworkInterfaceType is NetworkInterfaceType.Ppp
               || VpnNames().IsMatch(text);
    }

    [GeneratedRegex(@"VPN|WireGuard|TAP-Windows|OpenVPN|Tailscale|ZeroTier|NordLynx|Wintun|Cisco AnyConnect|Fortinet", RegexOptions.IgnoreCase)]
    private static partial Regex VpnNames();

    /// <summary>"netsh wlan show interfaces" kanalı: 14'ten büyükse 5 GHz. Kablolu ya da okunamazsa Bilinmiyor.</summary>
    private static async Task<CheckResult> WifiBandAsync() =>
        await WifiLink.ReadAsync() is { } output && WifiLink.Channel(output) is { } channel
            ? channel > 14 ? CheckResult.Passed : CheckResult.Problem
            : CheckResult.Unknown;

    private static T? Safe<T>(Func<T> read)
    {
        try { return read(); }
        catch (NetworkInformationException) { return default; }
    }
}
