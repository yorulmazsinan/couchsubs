// SPDX-License-Identifier: AGPL-3.0-only

import Darwin
import Foundation

/// Ağa duyuru (`NetworkNotice`, #1862): konsolun alt ağındaki boş adreslere birer baytlık tek hedefli UDP gönderir; çekirdek
/// bu adresleri ağa yayınla (ARP) sorar ve konsol bu cihazın kaydını yeniler. iPhone'un çoklu yayın izni gerekmez. Yalnız
/// oturum kuyruğunda.
public struct NetworkNoticeSender {
    private var round = Int.random(in: 0..<100)

    public init() {}

    /// Yapılamadıysa nedeni, yapıldıysa nil.
    public mutating func send(console: String, avoid: [String]) -> String? {
        // Duyuru oturumun adresinden çıkmalı: cihazın aynı ağda iki adresi olabilir (Wi-Fi + kablo), konsoldaki kayıt
        // oturumun adresine aittir.
        guard let local = NetworkAddress.routeSource(to: console),
              let adapter = NetworkAddress.candidates().first(where: { $0.address == local }) else {
            return NetworkNotice.Refusal.unknownAddress.rawValue
        }
        let prefix = inet_addr(adapter.netmask).nonzeroBitCount
        switch NetworkNotice.targets(local: local, prefix: prefix, pointToPoint: adapter.pointToPoint, console: console,
                                     avoid: avoid, round: round) {
        case .refused(let reason):
            return reason.rawValue
        case .targets(let targets):
            round += 1
            return Self.deliver(from: local, to: targets).map { "\(NetworkNotice.Refusal.sendFailed.rawValue) (hata \($0))" }
        }
    }

    /// Hiçbir adrese gönderilemediyse son hatanın numarası (errno), en az birine gönderildiyse nil.
    private static func deliver(from local: String, to targets: [String]) -> Int32? {
        let fd = socket(AF_INET, SOCK_DGRAM, 0)
        guard fd >= 0 else { return errno }
        defer { close(fd) }
        var source = address(local, port: 0)
        let bound = withUnsafePointer(to: &source) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        guard bound == 0 else { return errno }
        var failure: Int32 = 0
        var sent = 0
        for target in targets {
            var destination = address(target, port: NetworkNotice.port)
            var byte: UInt8 = 0
            let count = withUnsafePointer(to: &destination) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    sendto(fd, &byte, 1, MSG_DONTWAIT, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
            if count == 1 { sent += 1 } else { failure = errno }
        }
        return sent > 0 ? nil : failure
    }

    private static func address(_ text: String, port: UInt16) -> sockaddr_in {
        var result = sockaddr_in()
        result.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        result.sin_family = sa_family_t(AF_INET)
        result.sin_port = port.bigEndian
        result.sin_addr = in_addr(s_addr: inet_addr(text))
        return result
    }
}
