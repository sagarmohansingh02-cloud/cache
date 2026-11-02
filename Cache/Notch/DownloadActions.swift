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
    /// still in progress is shown in the Finder instead.
    func open(_ item: DownloadItem) {
        guard !item.isInProgress else {
            reveal([item])
            return
        }
        NSWorkspace.shared.open(item.url)
        controller?.close()
    }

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

    /// Gone from the shelf at once, into the Trash a few seconds later — the
    /// gap is the Undo. See `NotchController.trash(_:)`.
    func trash(_ items: [DownloadItem]) {
        let finished = items.filter { !$0.isInProgress }
        guard !finished.isEmpty else { return }
        controller?.trash(finished)
    }

    func undoTrash() {
        controller?.undoTrash()
    }

    /// The real move, once an Undo has run out. To the Trash, as the Finder
    /// does it — never deleted outright. Returns the paths that went.
    @discardableResult
    func moveToTrash(paths: [String]) -> [String] {
        var moved: [String] = []
        for path in paths {
            do {
                try FileManager.default.trashItem(at: URL(fileURLWithPath: path), resultingItemURL: nil)
                moved.append(path)
            } catch {
                NSLog("Cache: could not move \(path) to the Trash — \(error.localizedDescription)")
            }
        }
        watcher.forget(moved)
        return moved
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

    /// A drop anywhere uses the picks up. Where a file was moved, the shelf
    /// follows the folder on its own.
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
        menu.addItem(ActionMenuItem(several ? "Move \(picked.count) Files to Trash" : "Move to Trash") { [weak self] in
            self?.trash(picked)
        })
        return menu
    }

    // MARK: - The tab

    func show(_ tab: NotchModel.Tab) {
        controller?.switchTab(to: tab)
    }

    func openFolder() {
        NSWorkspace.shared.open(DownloadsWatcher.resolvedFolder(settings: settings))
        controller?.close()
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
