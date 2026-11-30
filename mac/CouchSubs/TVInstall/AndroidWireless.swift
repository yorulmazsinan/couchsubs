// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Android 11 ve sonrasının "Kablosuz hata ayıklama"sıyla kurulum isteği (#1433): TV'nin ekranda yazan bağlantı adresi (IP
/// ve port) ve ilk kurulumda eşleme penceresinin portu ile 6 haneli kod. Daha önce eşlenmiş TV'de kod boş bırakılır.
/// Eşleştirme ve TLS'li ADB yardımcıdadır (windows/src/CouchSubs.TvInstall/Android: AdbPairing, AdbTls, AdbWireless).
/// Windows'taki AndroidWireless (CouchSubs.Shell) ve telefonlardaki kurulum ekranıyla aynı kural ve metinler.
struct AndroidWireless: Equatable, Sendable {
    let host: String
    let port: Int
    var pairPort: Int?
    var code: String?

    /// Eşleme kodu ile mi (ilk kurulum)?
    var pairs: Bool { pairPort != nil && !(code ?? "").isEmpty }

    static let needPort: String.LocalizationValue =
        "With wireless debugging, type the TV's port too: the “IP address & Port” at the top of the TV's Wireless debugging screen (e.g. 192.168.1.20:41235)."
    static let needPairPort: String.LocalizationValue =
        "Next to the pairing code, type the IP address and port from the pairing window too (e.g. 192.168.1.20:37099)."
    static let needCode: String.LocalizationValue = "The pairing code has 6 digits. Type the code shown in the TV's pairing window."

    /// Formdaki üç alan → istek; olmazsa kullanıcıya gösterilecek metin.
    static func parse(address: String, pairAddress: String, code: String) -> (request: AndroidWireless?, problem: String?) {
        guard let target = parseAddress(address), target.port > 0 else { return (nil, String(localized: needPort)) }
        let digits = code.filter { $0.isASCII && $0.isNumber }
        if digits.isEmpty { return (AndroidWireless(host: target.host, port: target.port), nil) }
        guard digits.count == 6 else { return (nil, String(localized: needCode)) }
        // Eşleme penceresinin adresinde yalnız port yazıldıysa TV'nin adresi kullanılır.
        let trimmed = pairAddress.trimmingCharacters(in: .whitespacesAndNewlines)
        let pair: (host: String, port: Int)? = if let only = Int(trimmed), (1...65535).contains(only) { (target.host, only) }
            else { parseAddress(trimmed) }
        guard let window = pair, window.port > 0 else { return (nil, String(localized: needPairPort)) }
        // Eşleme penceresi ve bağlantı aynı TV'dedir (TV'nin iki adresi olsa da bağlantı adresi kullanılır).
        return (AndroidWireless(host: target.host, port: target.port, pairPort: window.port, code: digits), nil)
    }

    /// "192.168.1.20:41235" → (host, port); port yoksa 0. Geçersizse nil.
    static func parseAddress(_ text: String) -> (host: String, port: Int)? {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        let colons = trimmed.filter { $0 == ":" }.count
        guard colons == 1, let colon = trimmed.lastIndex(of: ":") else { return colons == 0 && isHost(trimmed) ? (trimmed, 0) : nil }
        let host = String(trimmed[..<colon])
        guard let port = Int(trimmed[trimmed.index(after: colon)...]), (1...65535).contains(port), isHost(host) else { return nil }
        return (host, port)
    }

    private static func isHost(_ host: String) -> Bool {
        !host.isEmpty && host.allSatisfy { $0.isASCII && ($0.isLetter || $0.isNumber || $0 == "." || $0 == "-") }
    }

    /// Yardımcının hatırladığı son kablosuz hata ayıklama portu (anahtar klasöründe `wireless.json`: adres → port).
    static func rememberedPort(host: String, keyDirectory: URL) -> UInt16? {
        guard let data = try? Data(contentsOf: keyDirectory.appendingPathComponent("wireless.json")),
              let ports = try? JSONDecoder().decode([String: Int].self, from: data),
              let port = ports[host], (1...65535).contains(port) else { return nil }
        return UInt16(port)
    }
}
