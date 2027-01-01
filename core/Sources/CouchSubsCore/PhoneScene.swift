// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Açık telefonun yerindeki sahnenin kaba görünüşü: telefonun gövdesini kaplayan 8×3 bloğun ortalama tonları. El titreyen
/// telefonda (#1385 CS-3XU7G3, CS-J2BUG2; Android beta.126) sıkı arama 30 sn'de 88 aramanın yalnız 13–37'sinde buluyor
/// ("kasa kenarı düz değil", "hoparlör yarığı yok"), iz benzerliği %0–55, telefon 1,0–1,1 sn'de kapanıp 0,7–8 sn'de yeniden
/// açılıyordu; her kapanışta TV'deki telefon kutusu siliniyordu. Kaba bloklar birkaç piksellik kaymadan etkilenmez: sahne
/// aynı kaldıkça telefon `GamePhoneTracker.steadyGraceMs`'e dek tutulur. Telefon indirilince yerinde oyunun sahnesi kalır,
/// blokların parlaklığı ya da deseni değişir (`same` tutmaz), telefon her zamanki sürede kapanır ve TV kutusu
/// beklemeden kalkar. Windows (PhoneScene.cs) ve Android (PhoneScene.kt) aynı örnekler ve eşikler.
enum PhoneScene {
    /// Blokların telefonun ekseni boyunca (0: hoparlör yarığı, 1: alt çentik) sınırları.
    static let along: [Double] = [0.0, 0.125, 0.25, 0.375, 0.5, 0.625, 0.75, 0.875, 1.0]
    /// Blokların eksene dik (boyun oranı) sınırları: telefonun gövdesi.
    static let across: [Double] = [-0.24, -0.08, 0.08, 0.24]
    /// Her bloğun içinde bir yönde örnek sayısı (3×3).
    static let steps = 3
    /// Ortalama ton (0–255) en çok bu kadar değişebilir.
    static let maxToneShift = 28.0
    /// Blok desenlerinin ilintisi (-1…1) en az bu olmalı (iki desenin de sapması `flatSpread`'den büyükse).
    static let minCorrelation = 0.45
    /// Blokların sapması (ton) bundan azsa desen düz sayılır: yalnız ortalamaya bakılır.
    static let flatSpread = 6.0
    /// İki desenin sapması en çok bu oranda farklı olabilir (düz telefon ekranının yerinde kalabalık sahne).
    static let maxSpreadRatio = 2.0

    /// `pose`'taki (görüntüye göre 0..1) telefonun blok ortalamaları (0–255); `raw` 400×225 ızgaranın ham tonu (dört noktanın
    /// tonu × 256).
    static func measure(_ pose: GamePhoneGeometry.Pose, raw: (Int, Int) -> Int) -> [Double]? {
        let topX = pose.topX * 400, topY = pose.topY * 225
        let axisX = (pose.bottomX - pose.topX) * 400, h = (pose.bottomY - pose.topY) * 225
        guard topX.isFinite, topY.isFinite, axisX.isFinite, h.isFinite, h > 20 else { return nil }
        var out: [Double] = []
        out.reserveCapacity((along.count - 1) * (across.count - 1))
        for i in 0..<(along.count - 1) {
            for j in 0..<(across.count - 1) {
                var sum = 0
                for a in 0..<steps {
                    let t = along[i] + (Double(a) + 0.5) / Double(steps) * (along[i + 1] - along[i])
                    for b in 0..<steps {
                        let r = across[j] + (Double(b) + 0.5) / Double(steps) * (across[j + 1] - across[j])
                        let x = Int((topX + t * axisX + r * h).rounded(.toNearestOrEven))
                        let y = Int((topY + t * h - r * axisX).rounded(.toNearestOrEven))
                        sum += raw(min(399, max(0, x)), min(224, max(0, y)))
                    }
                }
                out.append(Double(sum) / Double(steps * steps) / 1024)
            }
        }
        return out
    }

    /// Desenin ilintisi en az bu ise sahne kuşkusuz aynıdır: telefon indirilince yerinde kalan sahnenin ilintisi en çok 0,66,
    /// elde duran telefonun (sayfası değişmedikçe) ortancası 0,77–0,86 (#1616 videoları; #1862).
    static let certainCorrelation = 0.85

    /// Son gerçek gözlemdeki sahneyle benzerlik.
    enum Likeness: Equatable { case different, same, certain }

    /// Son gerçek gözlemdeki sahne (`recorded`) son yerde hâlâ aynı mı: ortalama ton `maxToneShift`'ten az değişmiş ve
    /// desen (iki taraf da düz değilse) en az `minCorrelation` ilintili.
    static func same(_ recorded: [Double], _ current: [Double]) -> Bool { likeness(recorded, current) != .different }

    /// `same`; desen `certainCorrelation` kadar ilintiliyse kuşkusuz aynı (düz desen kuşkusuz sayılmaz).
    static func likeness(_ recorded: [Double], _ current: [Double]) -> Likeness {
        guard recorded.count == current.count, !recorded.isEmpty else { return .different }
        let n = Double(recorded.count)
        let ma = recorded.reduce(0, +) / n, mb = current.reduce(0, +) / n
        guard abs(ma - mb) <= maxToneShift else { return .different }
        var sab = 0.0, saa = 0.0, sbb = 0.0
        for (a, b) in zip(recorded, current) {
            sab += (a - ma) * (b - mb)
            saa += (a - ma) * (a - ma)
            sbb += (b - mb) * (b - mb)
        }
        let sa = (saa / n).squareRoot(), sb = (sbb / n).squareRoot()
        if sa < flatSpread, sb < flatSpread { return .same }
        guard sa >= flatSpread, sb >= flatSpread, max(sa, sb) <= maxSpreadRatio * min(sa, sb) else { return .different }
        let correlation = sab / (saa * sbb).squareRoot()
        return correlation >= certainCorrelation ? .certain : correlation >= minCorrelation ? .same : .different
    }

    /// İki desenin ilintisi (-1…1; günlük için). Desenlerden biri düzse 0.
    static func correlation(_ recorded: [Double], _ current: [Double]) -> Double {
        guard recorded.count == current.count, !recorded.isEmpty else { return 0 }
        let n = Double(recorded.count)
        let ma = recorded.reduce(0, +) / n, mb = current.reduce(0, +) / n
        var sab = 0.0, saa = 0.0, sbb = 0.0
        for (a, b) in zip(recorded, current) {
            sab += (a - ma) * (b - mb)
            saa += (a - ma) * (a - ma)
            sbb += (b - mb) * (b - mb)
        }
        return saa > 0 && sbb > 0 ? sab / (saa * sbb).squareRoot() : 0
    }
}

/// Altyazı hattının kendi telefon takibinde sahneyle tutma (`PhoneScene`; izleyiciyle aynı eşikler ve süreler). Hat telefonu
/// üç aramada bulamayınca bırakıyordu: izleyici sahne aynı diye telefonu açık tutarken telefonun satırları altyazıya
/// sızabiliyordu (#1862). Yanlış ölçülen telefon (`GamePhoneGeometry.within`) da burada ayıklanır. Windows
/// (PhoneSceneKeeper.cs) ve Android (PhoneSceneKeeper.kt) aynı.
struct PhoneSceneKeeper: Sendable {
    private(set) var recorded: [Double]?
    private var recordedAt = 0
    private var seenAt = 0
    private var sightings = 0

    /// Bu aramanın sonucu: `found` bulunan telefon (yoksa nil), `shown` süzgecin tuttuğu telefon; `measure` karede verilen
    /// yerin sahnesi. `holds`: telefon bulunamadı, sahnesiyle tutuluyor; `misread`: bulunan yer tutulan telefonun yanlış
    /// ölçüsü, tutulan yer geçerli.
    mutating func observe(found: GamePhoneGeometry.Pose?, shown: GamePhoneGeometry.Pose?, now: Int,
                          measure: (GamePhoneGeometry.Pose) -> [Double]?) -> (holds: Bool, misread: Bool) {
        guard let shown else {
            reset()
            if let found { record(found, now: now, measure: measure) }
            return (false, false)
        }
        let steady = sightings >= GamePhoneTracker.steadySightings
        if let found {
            if steady, GamePhoneGeometry.within(found, shown), likeness(shown, measure) != .different {
                seenAt = now
                return (false, true)
            }
            if GamePhoneGeometry.within(shown, found) { recorded = nil }
            record(found, now: now, measure: measure)
            return (false, false)
        }
        guard steady, now >= seenAt else { return (false, false) }
        switch likeness(shown, measure) {
        case .different: return (false, false)
        case .same: return (now - seenAt < GamePhoneTracker.steadyGraceMs, false)
        case .certain: return (now - seenAt < GamePhoneTracker.certainGraceMs, false)
        }
    }

    private func likeness(_ pose: GamePhoneGeometry.Pose, _ measure: (GamePhoneGeometry.Pose) -> [Double]?) -> PhoneScene.Likeness {
        guard let recorded, let current = measure(pose) else { return .different }
        return PhoneScene.likeness(recorded, current)
    }

    private mutating func record(_ pose: GamePhoneGeometry.Pose, now: Int, measure: (GamePhoneGeometry.Pose) -> [Double]?) {
        seenAt = now
        sightings += 1
        guard recorded == nil || now < recordedAt || now - recordedAt >= GamePhoneTracker.printRefreshMs, let fresh = measure(pose) else { return }
        recorded = fresh
        recordedAt = now
    }

    mutating func reset() {
        recorded = nil
        recordedAt = 0
        seenAt = 0
        sightings = 0
    }
}
