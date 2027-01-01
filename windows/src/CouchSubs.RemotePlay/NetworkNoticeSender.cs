// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CouchSubs.Core;

namespace CouchSubs.RemotePlay;

/// <summary>
/// Ağa duyuru (<see cref="NetworkNotice"/>, #1862): konsolun alt ağındaki boş adreslere birer baytlık UDP gönderir; işletim
/// sistemi bu adresleri ağa yayınla (ARP) sorar ve konsol bu bilgisayarın kaydını yeniler. Yalnız oturum kuyruğunda.
/// </summary>
internal sealed class NetworkNoticeSender
{
    private int round = Random.Shared.Next(100);

    /// <summary>Yapılamadıysa nedeni, yapıldıysa null.</summary>
    public string? Send(string console, IReadOnlyList<string> avoid)
    {
        try
        {
            if (!IPAddress.TryParse(console, out var host) || host.AddressFamily != AddressFamily.InterNetwork) return NetworkNotice.UnknownAddress;
            // Bağlı UDP soketi paket göndermez; konsola giden yolun kaynak adresini söyler. Duyuru aynı adresten çıkmalı:
            // bilgisayarın aynı ağda iki adresi olabilir (Wi-Fi + kablo), konsoldaki kayıt oturumun adresine aittir.
            using var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            route.Connect(host, NetworkNotice.Port);
            if (route.LocalEndPoint is not IPEndPoint { Address: var local } || Adapter(local) is not { } adapter) return NetworkNotice.UnknownAddress;
            var choice = NetworkNotice.Select(local.ToString(), adapter.Prefix, adapter.PointToPoint, console, avoid, round);
            if (choice.Refusal is { } refusal) return refusal;
            round++;
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(local, 0));
            return choice.Targets.Count(target => Delivered(socket, target)) > 0 ? null : NetworkNotice.SendFailed;
        }
        catch (Exception error) when (error is SocketException or NetworkInformationException)
        {
            // Ağ o an yok (soket açılamadı, yol yok).
            return NetworkNotice.SendFailed;
        }
    }

    private static bool Delivered(Socket socket, string target)
    {
        try { return socket.SendTo([0], new IPEndPoint(IPAddress.Parse(target), NetworkNotice.Port)) == 1; }
        catch (SocketException) { return false; }
    }

    /// <summary>Bu adresi taşıyan bağdaştırıcının alt ağ uzunluğu.</summary>
    private static (int Prefix, bool PointToPoint)? Adapter(IPAddress local)
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                if (unicast.Address.Equals(local))
                    return (unicast.PrefixLength, adapter.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel);
        return null;
    }
}
