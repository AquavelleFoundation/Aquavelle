// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
import Foundation
import SwiftUI

// One existing public brand source; native semantic backgrounds/metrics remain system-owned.
enum WatchBrand {
    private static let accents: [String: String] = {
        guard let url = Bundle.main.url(forResource: "tokens", withExtension: "json"),
              let data = try? Data(contentsOf: url), data.count <= 2_048,
              let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              root["paletteMode"] as? String == "brand-overlay-v1",
              let colours = root["colours"] as? [String: Any], let accent = colours["Accent"] as? [String: String] else { return [:] }
        return accent
    }()
    static func accent(for scheme: ColorScheme) -> Color {
        guard let hex = accents[scheme == .dark ? "dark" : "light"], hex.count == 7, hex.first == "#",
              let rgb = UInt32(hex.dropFirst(), radix: 16) else { return .accentColor }
        return Color(.sRGB, red: Double((rgb >> 16) & 255) / 255,
                     green: Double((rgb >> 8) & 255) / 255, blue: Double(rgb & 255) / 255, opacity: 1)
    }
}
