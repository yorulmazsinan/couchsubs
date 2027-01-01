// SPDX-License-Identifier: AGPL-3.0-only
package com.couchsubs.mobile.remoteplay

import com.couchsubs.mobile.core.NetworkNotice
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface

/**
 * Ağa duyuru ([NetworkNotice], #1862): konsolun alt ağındaki boş adreslere birer baytlık UDP gönderir; çekirdek bu adresleri
 * ağa yayınla (ARP) sorar ve konsol bu telefonun kaydını yeniler. Yeni izin gerekmez. Yalnız oturum kuyruğunda.
 */
internal class NetworkNoticeSender {
    private var round = (0 until 100).random()

    /** Yapılamadıysa nedeni, yapıldıysa null. */
    fun send(console: String, avoid: List<String>): String? {
        try {
            // Bağlı UDP soketi paket göndermez; konsola giden yolun kaynak adresini söyler. Duyuru aynı adresten çıkmalı:
            // telefonun aynı ağda iki adresi olabilir (çift Wi-Fi), konsoldaki kayıt oturumun adresine aittir.
            val local = DatagramSocket().use { socket ->
                socket.connect(InetAddress.getByName(console), NetworkNotice.PORT)
                socket.localAddress
            }
            val adapter = local?.let(NetworkInterface::getByInetAddress)
            val prefix = adapter?.interfaceAddresses?.firstOrNull { it.address == local }?.networkPrefixLength?.toInt()
                ?: return NetworkNotice.Refusal.UNKNOWN_ADDRESS.text
            val targets = when (val choice = NetworkNotice.targets(local.hostAddress.orEmpty(), prefix, adapter.isPointToPoint, console, avoid, round)) {
                is NetworkNotice.Choice.Refused -> return choice.reason.text
                is NetworkNotice.Choice.Targets -> choice.addresses
            }
            round++
            val sent = DatagramSocket(InetSocketAddress(local, 0)).use { socket ->
                targets.count { target ->
                    runCatching { socket.send(DatagramPacket(ByteArray(1), 1, InetAddress.getByName(target), NetworkNotice.PORT)) }.isSuccess
                }
            }
            return if (sent > 0) null else NetworkNotice.Refusal.SEND_FAILED.text
        } catch (error: Exception) {
            // Ağ o an yok (soket açılamadı, yol yok); ileti adres içerebildiği için günlüğe yazılmaz.
            return NetworkNotice.Refusal.SEND_FAILED.text
        }
    }
}
