// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
import SwiftUI

@main
struct AquavelleWatchApp: App {
    @StateObject private var model = GlanceModel()
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.isLuminanceReduced) private var isLuminanceReduced
    var body: some Scene {
        WindowGroup {
            NavigationStack { ProjectGlanceView(model: model) }
                .tint(WatchBrand.accent(for: colorScheme))
                .onAppear { model.start(); model.setActive(scenePhase == .active && !isLuminanceReduced) }
                .onChange(of: scenePhase) { _, phase in model.setActive(phase == .active && !isLuminanceReduced) }
                .onChange(of: isLuminanceReduced) { _, reduced in model.setActive(scenePhase == .active && !reduced) }
        }
    }
}

private struct ProjectGlanceView: View {
    @ObservedObject var model: GlanceModel
    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                Text("Aquavelle").font(.headline)
                if let copy = model.visibleCopy {
                    Text(copy.title).font(.headline).privacySensitive()
                    Text("copy.saved").font(.caption)
                    Text(copy.copiedAt, style: .time).font(.caption)
                    Text("copy.expires").font(.caption)
                    Text(copy.expiresAt, style: .time).font(.caption)
                    if copy.tasks.isEmpty { Text("tasks.empty") }
                    ForEach(copy.tasks) { task in
                        HStack(alignment: .top) {
                            Image(systemName: task.completed ? "checkmark.circle.fill" : "circle")
                                .accessibilityLabel(Text(task.completed ? "task.complete" : "task.open"))
                            Text(task.title).privacySensitive()
                        }.accessibilityElement(children: .combine)
                    }
                    Button(action: model.continueOnActivePhone) { Label("continuation.offer", systemImage: "iphone") }
                        .disabled(!model.canContinueOnPhone)
                    Text("continuation.instructions").font(.caption)
                    if model.continuationStatus != .idle {
                        Text(LocalizedStringKey("continuation." + model.continuationStatus.rawValue)).font(.caption)
                    }
                }
                if model.status == .hidden {
                    Text("copy.hidden")
                    Button(action: model.reveal) { Label("copy.reveal", systemImage: "eye") }
                } else if model.visibleCopy == nil { Text(LocalizedStringKey("status." + model.status.rawValue)) }
                if !model.phoneReachable { Label("phone.absent", systemImage: "iphone.slash").font(.caption) }
                if model.visibleCopy != nil || model.status == .hidden {
                    Button(role: .destructive, action: model.forget) { Label("copy.forget", systemImage: "trash") }
                }
                NavigationLink(destination: WatchAboutView()) { Label("about.title", systemImage: "info.circle") }
            }.frame(maxWidth: .infinity, alignment: .leading)
        }.scenePadding().navigationTitle("workspace.title")
    }
}
