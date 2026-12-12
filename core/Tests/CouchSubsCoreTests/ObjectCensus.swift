// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Bellek ölçümü yardımcısı: kökten erişilen nesne ağacında her özellik yolunun altındaki düğüm sayısı (`Mirror`).
/// İki ölçüm arasında büyüyen yol, sınırsız biriken koleksiyonu gösterir.
enum ObjectCensus {
    /// Yol → altındaki düğüm sayısı (dizi elemanları "[]" altında toplanır; sınıflar bir kez sayılır).
    static func take(_ roots: [(String, Any)], depth: Int = 6) -> [String: Int] {
        var out: [String: Int] = [:]
        var seen = Set<ObjectIdentifier>()
        for (name, root) in roots { _ = walk(root, path: name, depth: depth, out: &out, seen: &seen) }
        return out
    }

    private static func walk(_ value: Any, path: String, depth: Int, out: inout [String: Int], seen: inout Set<ObjectIdentifier>) -> Int {
        let mirror = Mirror(reflecting: value)
        if mirror.displayStyle == .class {
            let id = ObjectIdentifier(value as AnyObject)
            if seen.contains(id) { return 1 }
            seen.insert(id)
        }
        if let text = value as? String { return 1 + text.utf8.count / 64 }
        var total = 1
        let isCollection = [.collection, .set, .dictionary].contains(mirror.displayStyle)
        var mirrors: [Mirror] = [mirror]
        var parent = mirror.superclassMirror
        while let p = parent { mirrors.append(p); parent = p.superclassMirror }
        for m in mirrors {
            for (index, child) in m.children.enumerated() {
                let label = isCollection ? "[]" : (child.label ?? "\(index)")
                let childPath = path + "." + label
                let n = walk(child.value, path: childPath, depth: depth - 1, out: &out, seen: &seen)
                total += n
            }
        }
        if depth > 0 { out[path, default: 0] += total }
        return total
    }

    static func printGrowth(from old: [String: Int], to new: [String: Int], round: Int) {
        let grown = new.compactMap { key, value -> (String, Int, Int)? in
            let before = old[key] ?? 0
            return value > before + 20 ? (key, before, value) : nil
        }.sorted { $0.2 - $0.1 > $1.2 - $1.1 }
        let top = grown.prefix(25).map { "\($0.0): \($0.1)→\($0.2)" }
        print("SAYIM tur \(round): " + (top.isEmpty ? "büyüyen yok" : top.joined(separator: " | ")))
    }
}
