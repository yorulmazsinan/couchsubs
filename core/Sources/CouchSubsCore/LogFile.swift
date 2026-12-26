// SPDX-License-Identifier: AGPL-3.0-only

import Darwin
import Foundation

/// Günlük dosyasına satır ekler ve dosyayı satırlar arasında açık tutar. Dosya her satırda açılıp kapatılınca sistem
/// kapanışta son sayfayı diske gönderiyor, 100 baytlık satır 16 KB'lık yazma oluyordu; App Store'un disk yazma
/// kayıtlarının (günde 1 GB'ı geçen iPhone'lar) ~%90'ı bu iki günlüktendi. Açık dosyada satır yine hemen çekirdeğe
/// yazılır (uygulama çökse de kaybolmaz), diske sistem toplu gönderir: ölçümde 600 satır 9,7 MB yerine 0,2 MB.
/// Tek kuyruktan kullanılır.
public final class LogFile {
    private var descriptor: Int32 = -1
    private var path = ""
    /// Dosyanın kaç kez açıldığı (testler).
    private(set) var opens = 0

    public init() {}

    deinit { close() }

    /// `data`yı `file`ın sonuna ekler. Klasör ya da dosya yoksa oluşturur; dosya silinmiş, taşınmış ya da yerine başkası
    /// konmuşsa yenisini açar. Boyut `maxBytes`ı aşacaksa önce `rotate` çağrılır (dosyayı taşır ya da kısaltır).
    public func append(_ data: Data, to file: URL, maxBytes: Int, rotate: (URL) throws -> Void) throws {
        try open(file)
        if try size() + data.count > maxBytes {
            close()
            try rotate(file)
            try open(file)
        }
        do {
            try write(data)
        } catch {
            // Disk doluysa ya da dosya artık yazılamıyorsa sonraki satır baştan dener.
            close()
            throw error
        }
    }

    public func close() {
        if descriptor >= 0 { Darwin.close(descriptor) }
        descriptor = -1
    }

    private func open(_ file: URL) throws {
        if descriptor >= 0, path == file.path, isCurrent { return }
        close()
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        path = file.path
        // O_CLOEXEC: Mac'te başlatılan yardımcı süreçlere (TV kurulumu, yazı tanıma) geçmesin.
        descriptor = Darwin.open(path, O_WRONLY | O_APPEND | O_CREAT | O_CLOEXEC, 0o644)
        guard descriptor >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        opens += 1
    }

    /// Yoldaki dosya hâlâ açık olan dosya mı.
    private var isCurrent: Bool {
        var opened = stat(), onDisk = stat()
        guard fstat(descriptor, &opened) == 0, stat(path, &onDisk) == 0 else { return false }
        return opened.st_ino == onDisk.st_ino && opened.st_dev == onDisk.st_dev
    }

    private func size() throws -> Int {
        var info = stat()
        guard fstat(descriptor, &info) == 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        return Int(info.st_size)
    }

    private func write(_ data: Data) throws {
        try data.withUnsafeBytes { bytes in
            var sent = 0
            while sent < bytes.count {
                let count = Darwin.write(descriptor, bytes.baseAddress! + sent, bytes.count - sent)
                if count > 0 {
                    sent += count
                } else if count == 0 || errno != EINTR {
                    throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
                }
            }
        }
    }
}
