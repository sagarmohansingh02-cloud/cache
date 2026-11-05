import AppKit
import SwiftUI

/// Everything the Downloads tab can do with a file, in one place — the
/// counterpart of `ClipActions` for the other shelf.
///
/// The views stay declarative and hold no references to windows, the
/// pasteboard or the file system; they call these.
@MainActor
final class DownloadActions {
    let watcher: DownloadsWatcher
    let settings: AppSettings
    private let monitor: ClipboardMonitor
    weak var controller: NotchController?

    init(watcher: DownloadsWatcher, monitor: ClipboardMonitor, settings: AppSettings) {
        self.watcher = watcher
        self.monitor = monitor
        self.settings = settings
    }

    // MARK: - Using a file

    /// In its own app, as a double-click in the Finder would. A download
    /// still arriving is shown in the Finder instead.
    func open(_ item: DownloadItem) {
        guard !item.isInProgress else {
            reveal([item])
            return
        }
        NSWorkspace.shared.open(item.url)
        controller?.close()
    }

    /// Selected in a Finder window, wherever it was saved.
    func reveal(_ items: [DownloadItem]) {
        guard !items.isEmpty else { return }
        NSWorkspace.shared.activateFileViewerSelecting(items.map(\.url))
        controller?.close()
    }

    func preview(_ item: DownloadItem) {
        guard !item.isInProgress else { return }
        controller?.showDownloadPreview(for: item)
    }

    /// The files themselves on the clipboard: ⌘V in a Finder window pastes
    /// copies, in a message attaches them. Cache's own history doesn't
    /// record it — the two shelves stay apart.
    func copy(_ items: [DownloadItem]) {
        let urls = items.filter { !$0.isInProgress }.map { $0.url as NSURL }
        guard !urls.isEmpty else { return }
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        pasteboard.writeObjects(urls)
        monitor.acknowledgeSelfCopy()
        controller?.confirmDownloadCopy(of: items.first?.id)
    }

    // MARK: - Taking things off the shelf

    /// Off the shelf; the file stays where it is. Undoable for a few seconds.
    func remove(_ items: [DownloadItem]) {
        let saved = items.filter { !$0.isInProgress }
        guard !saved.isEmpty else { return }
        controller?.removeDownloads(saved, trashing: false)
    }

    /// The file itself to the Trash, and off the shelf. Undoable for a few
    /// seconds — until then the file hasn't moved.
    func trash(_ items: [DownloadItem]) {
        let saved = items.filter { !$0.isInProgress }
        guard !saved.isEmpty else { return }
        controller?.removeDownloads(saved, trashing: true)
    }

    func undoRemoval() {
        controller?.undoRemoval()
    }

    /// The real removal, once its Undo has run out. Files go to the Trash,
    /// as the Finder does it — never deleted outright.
    func finishRemoval(of items: [DownloadItem], trashing: Bool) {
        if trashing {
            for item in items {
                do {
                    try FileManager.default.trashItem(at: item.url, resultingItemURL: nil)
                } catch {
                    NSLog("Cache: could not move \(item.name) to the Trash — \(error.localizedDescription)")
                }
            }
        }
        watcher.forget(items.map(\.id))
    }

    // MARK: - Picking and dragging

    func togglePick(_ item: DownloadItem) {
        guard let model = controller?.model, !item.isInProgress else { return }
        withAnimation(Theme.select) {
            if model.downloadSelection.contains(item.id) {
                model.downloadSelection.remove(item.id)
            } else {
                model.downloadSelection.insert(item.id)
            }
        }
    }

    /// What acting on `item` covers: every picked download when it is one
    /// of them, newest first; otherwise just itself.
    func picked(with item: DownloadItem) -> [DownloadItem] {
        guard let model = controller?.model, model.downloadSelection.contains(item.id) else { return [item] }
        return watcher.items.filter { model.downloadSelection.contains($0.id) && !$0.isInProgress }
    }

    func dragFiles(for item: DownloadItem) -> [URL] {
        picked(with: item).map(\.url)
    }

    /// A drop anywhere uses the picks up.
    func dragEnded(_ operation: NSDragOperation) {
        guard !operation.isEmpty, let model = controller?.model, !model.downloadSelection.isEmpty else { return }
        withAnimation(Theme.select) { model.downloadSelection.removeAll() }
    }

    /// Right-click on a card.
    func menu(for item: DownloadItem) -> NSMenu {
        let menu = NSMenu()
        guard !item.isInProgress else {
            menu.addItem(ActionMenuItem("Show in Finder") { [weak self] in self?.reveal([item]) })
            return menu
        }

        let picked = picked(with: item)
        let several = picked.count > 1
        menu.addItem(ActionMenuItem("Open") { [weak self] in self?.open(item) })
        menu.addItem(ActionMenuItem("Quick Look") { [weak self] in self?.preview(item) })
        menu.addItem(ActionMenuItem("Show in Finder") { [weak self] in self?.reveal(picked) })
        menu.addItem(.separator())
        menu.addItem(ActionMenuItem(several ? "Copy \(picked.count) Files" : "Copy") { [weak self] in self?.copy(picked) })
        menu.addItem(.separator())
        menu.addItem(ActionMenuItem(several ? "Remove \(picked.count) from Downloads" : "Remove from Downloads") { [weak self] in
            self?.remove(picked)
        })
        menu.addItem(ActionMenuItem(several ? "Move \(picked.count) Files to Trash" : "Move File to Trash") { [weak self] in
            self?.trash(picked)
        })
        return menu
    }

    // MARK: - The tab

    func show(_ tab: NotchModel.Tab) {
        controller?.switchTab(to: tab)
    }

    func registerStrip(_ scrollView: NSScrollView) {
        controller?.registerDownloadStrip(scrollView)
    }

    func scrollStripToStart() {
        controller?.scrollStripToStart()
    }

    func openPrivacySettings() {
        controller?.actions.openPrivacySettings()
    }

    func openSettings() {
        controller?.openSettingsWindow()
    }
}
