import AppKit
import SwiftUI

/// The Downloads tab: everything you have downloaded — from any app, into
/// any folder — newest first, each one ready to be dragged where it goes.
///
/// It lives under the same search field as the clipboard but shares nothing
/// else with it — downloads never enter the clipboard history.
struct DownloadsShelfView: View {
    @Bindable var model: NotchModel
    let actions: DownloadActions
    let watcher: DownloadsWatcher

    var body: some View {
        let index = DownloadIndex(
            items: watcher.items,
            filter: model.downloadFilter,
            query: model.query,
            hidden: Set(model.pendingRemovals)
        )

        VStack(alignment: .leading, spacing: 0) {
            DownloadChipBar(model: model, index: index)
                .frame(height: Theme.Notch.chipHeight)
                .padding(.top, Theme.Notch.chipTopGap)

            DownloadStrip(
                items: index.visible,
                model: model,
                actions: actions,
                watcher: watcher,
                notice: notice,
                emptyMessage: watcher.isReady ? emptyMessage : nil
            )
            .frame(height: Theme.Notch.card.height + 8)
            .padding(.top, Theme.Notch.cardTopGap - 4)
        }
        .onChange(of: model.commandCount) { _, _ in
            perform(model.command, visible: index.visible)
        }
        .onChange(of: model.query) { _, _ in model.downloadCursor = nil }
        .onChange(of: model.downloadFilter) { _, _ in model.downloadCursor = nil }
    }

    // MARK: - Empty and blocked states

    private var notice: StripNotice? {
        guard case .needsAccess(let folders) = watcher.status, !folders.isEmpty else { return nil }
        let names = ListFormatter.localizedString(byJoining: folders.map(\.lastPathComponent))
        return StripNotice(
            symbol: "lock",
            title: "Some folders are closed to Cache",
            detail: "Allow Cache to open \(names) in Privacy & Security, so downloads saved there show up.",
            button: "Allow Access",
            action: actions.openPrivacySettings
        )
    }

    private var emptyMessage: String {
        if !model.query.trimmingCharacters(in: .whitespaces).isEmpty {
            return "No download matches “\(model.query)”."
        }
        switch model.downloadFilter {
        case .all: return "Nothing downloaded yet. Whatever you download — from any app, into any folder — lands here, ready to drag where it goes."
        case .kind(let kind): return "No \(kind.pluralName.lowercased()) downloaded yet."
        }
    }

    // MARK: - Keyboard

    private func perform(_ command: NotchModel.Command?, visible: [DownloadItem]) {
        guard model.tab == .downloads, let command, !visible.isEmpty else { return }
        let current = model.downloadCursor.flatMap { id in visible.firstIndex { $0.id == id } }

        switch command {
        case .move(let step):
            let next = current.map { min(max($0 + step, 0), visible.count - 1) } ?? 0
            withAnimation(Theme.select) { model.downloadCursor = visible[next].id }
        case .copySelection:
            // Return opens — the newest download, if the keyboard is on none.
            actions.open(visible[current ?? 0])
        case .previewSelection:
            if let current { actions.preview(visible[current]) }
        case .deleteSelection:
            let targets = picked(in: visible, current: current)
            guard let last = targets.last.flatMap({ item in visible.firstIndex { $0.id == item.id } }) else { return }
            let remaining = visible.filter { item in !targets.contains { $0.id == item.id } }
            let following = visible[(last + 1)...].first { item in remaining.contains { $0.id == item.id } }
            // Off the shelf, as ⌘⌫ deletes a clip. The file stays where it is.
            actions.remove(targets)
            model.downloadCursor = following?.id ?? remaining.last?.id
        case .copyNumber(let number):
            if visible.indices.contains(number - 1) { actions.copy([visible[number - 1]]) }
        case .copyFiles:
            let targets = picked(in: visible, current: current)
            if !targets.isEmpty { actions.copy(targets) }
        }
    }

    /// The ⌘-clicked downloads, or else the one the keyboard is on.
    private func picked(in visible: [DownloadItem], current: Int?) -> [DownloadItem] {
        if !model.downloadSelection.isEmpty {
            return visible.filter { model.downloadSelection.contains($0.id) && !$0.isInProgress }
        }
        return current.map { [visible[$0]] } ?? []
    }
}

// MARK: - Chips

private struct DownloadChipBar: View {
    @Bindable var model: NotchModel
    let index: DownloadIndex

    @Namespace private var selection

    private struct Chip: Identifiable {
        let title: String
        let filter: DownloadFilter
        var id: DownloadFilter { filter }
    }

    /// All first, then only the kinds actually in the folder.
    private var chips: [Chip] {
        var chips = [Chip(title: "All", filter: .all)]
        for kind in DownloadKind.allCases
        where index.count(for: .kind(kind)) > 0 || model.downloadFilter == .kind(kind) {
            chips.append(Chip(title: kind.pluralName, filter: .kind(kind)))
        }
        return chips
    }

    var body: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) {
                ForEach(chips) { chip in
                    FilterChip(
                        title: chip.title,
                        count: index.count(for: chip.filter),
                        isActive: model.downloadFilter == chip.filter,
                        selection: selection
                    ) {
                        withAnimation(Theme.select) { model.downloadFilter = chip.filter }
                    }
                }
            }
            .padding(.horizontal, Theme.Notch.shoulderRadius + Theme.Notch.sidePadding)
            .frame(height: Theme.Notch.chipHeight)
        }
        .scrollClipDisabled()
    }
}

// MARK: - Strip

private struct DownloadStrip: View {
    let items: [DownloadItem]
    @Bindable var model: NotchModel
    let actions: DownloadActions
    let watcher: DownloadsWatcher
    let notice: StripNotice?
    let emptyMessage: String?

    var body: some View {
        let inset = Theme.Notch.shoulderRadius + Theme.Notch.sidePadding

        ScrollViewReader { proxy in
            ScrollView(.horizontal, showsIndicators: false) {
                LazyHStack(spacing: Theme.Notch.cardSpacing) {
                    if let notice {
                        NoticeCard(notice: notice)
                    }
                    if items.isEmpty, notice == nil, let emptyMessage {
                        EmptyCard(message: emptyMessage)
                    }
                    ForEach(Array(items.enumerated()), id: \.element.id) { position, item in
                        DownloadCardView(
                            item: item,
                            model: model,
                            actions: actions,
                            progress: item.isInProgress ? watcher.progress(for: item) : nil,
                            shortcutNumber: position < 9 ? position + 1 : nil
                        )
                        .id(item.id)
                    }
                }
                .padding(.horizontal, inset)
                .padding(.vertical, 4)
                .background(EnclosingScrollViewReader { actions.registerStrip($0) })
            }
            .mask { StripEdgeMask() }
            // New downloads slide in at the front; removed ones close the gap.
            .animation(Theme.select, value: items.map(\.id))
            .onChange(of: model.downloadFilter) { _, _ in actions.scrollStripToStart() }
            .onChange(of: model.query) { _, _ in actions.scrollStripToStart() }
            .onChange(of: model.downloadCursor) { _, cursor in
                guard let cursor else { return }
                withAnimation(Theme.select) { proxy.scrollTo(cursor, anchor: .center) }
            }
        }
    }
}
