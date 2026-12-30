// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
import Foundation
import SwiftUI

enum WatchAbout {
    static var version: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "—" }
    static var build: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "—" }
    static var sourceArchive: URL? {
        guard let path = Bundle.main.url(forResource: "readiness", withExtension: "json"),
              let data = try? Data(contentsOf: path), data.count <= 4_096,
              let record = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              record["sourceVersion"] as? String == version,
              let raw = record["sourceArchive"] as? String, let url = URL(string: raw), url.scheme == "https",
              url.host?.isEmpty == false, url.user == nil, url.password == nil else { return nil }
        return url
    }
    static func bundledText(_ name: String) -> String {
        guard let url = Bundle.main.url(forResource: name, withExtension: nil),
              let value = try? String(contentsOf: url, encoding: .utf8) else {
            return NSLocalizedString("about.text.unavailable", comment: "Missing bundled legal text")
        }
        return value
    }
}
struct WatchAboutView: View {
    var body: some View {
        List {
            Text("Aquavelle")
            Text(WatchAbout.version + " (" + WatchAbout.build + ")").font(.caption)
            NavigationLink("about.license") { ScrollView { Text(WatchAbout.bundledText("LICENSE")).font(.caption) }.scenePadding() }
            NavigationLink("about.notice") { ScrollView { Text(WatchAbout.bundledText("NOTICE")).font(.caption) }.scenePadding() }
            if let source = WatchAbout.sourceArchive { Link("about.source", destination: source) }
            else { Text("about.source.unavailable").font(.caption) }
        }.navigationTitle("about.title")
    }
}
