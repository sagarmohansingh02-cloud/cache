import AppKit
import SwiftData
import SwiftUI

/// Owns the notch: its window, the zones that open it, and the rules for when
/// it opens and closes.
///
/// The SwiftUI content is built once, when the app starts, and kept. Opening
/// is a state change the content animates; the window itself is never resized
/// while it is on screen (that aborts the process inside AppKit's layout
/// pass), only moved while hidden when the pointer changes display.
@MainActor
final class NotchController {
    let model: NotchModel
    let actions: ClipActions
    let downloadActions: DownloadActions

    private let settings: AppSettings
    private let watcher: ScreenshotWatcher
    private let downloads: DownloadsWatcher
    private let container: ModelContainer

    private var panel: NotchPanel?
    private var hotZones: [HotZoneWindow] = []
    private let scroller = StripScroller()
    private let detail = DetailWindowController()
    /// The two strips' scroll views. Only the tab on screen has one at a
    /// time; the mouse wheel steers whichever that is.
    private weak var clipStrip: NSScrollView?
    private weak var downloadStrip: NSScrollView?

    /// Watches the pointer only while the panel is open. Nothing runs on
    /// mouse movement while it is closed.
    private var pointerMonitors: [Any] = []
    private var pointerHasBeenInside = false

    private var pendingOpen: DispatchWorkItem?
    private var pendingClose: DispatchWorkItem?
    private var peekTimer: DispatchWorkItem?
    /// Makes pending deletes final. Runs on its own clock, not the panel's:
    /// closing the notch doesn't cut an Undo short.
    private var deletionTimer: DispatchWorkItem?
    /// The same, for downloads on their way off the shelf.
    private var removalTimer: DispatchWorkItem?
    /// Each removal, so one Undo brings back everything it took.
    private var removalBatches: [(items: [DownloadItem], trashing: Bool)] = []
    /// Downloads that have finished during the current peek.
    private var peekDownloads = 0
    private var observers: [NSObjectProtocol] = []

    /// Set by the app so the gear can reach the Settings window.
    var showSettings: () -> Void = {}

    /// How long the pointer must rest in the notch before it opens. Long
    /// enough that sweeping across the menu bar doesn't trigger it, short
    /// enough to feel immediate.
    private static let hoverIntent: TimeInterval = 0.07
    private static let peekDuration: TimeInterval = 1.6
    /// How long a deleted card can still be brought back.
    private static let undoWindow: TimeInterval = 5

    init(
        container: ModelContainer,
        store: ClipStore,
        monitor: ClipboardMonitor,
        watcher: ScreenshotWatcher,
        downloads: DownloadsWatcher,
        settings: AppSettings
    ) {
        let screen = NotchGeometry.screenWithPointer() ?? NSScreen.screens[0]
        self.model = NotchModel(metrics: NotchMetrics(screen: screen))
        self.actions = ClipActions(store: store, monitor: monitor, settings: settings, watcher: watcher)
        self.downloadActions = DownloadActions(watcher: downloads, monitor: monitor, settings: settings)
        self.settings = settings
        self.watcher = watcher
        self.downloads = downloads
        self.container = container
        actions.controller = self
        downloadActions.controller = self
    }

    func start() {
        makePanel()
        rebuildHotZones()

        settings.onOpensOnHoverChanged = { [weak self] in self?.rebuildHotZones() }
        observers.append(NotificationCenter.default.addObserver(
            forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated { self?.screensChanged() }
        })
        observers.append(NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didWakeNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated { self?.screensChanged() }
        })
    }

    private func makePanel() {
        let panel = NotchPanel(contentRect: model.metrics.panelFrame)
        panel.acceptsMouseMovedEvents = true
        panel.contentView = PanelHostingView(
            rootView: NotchRootView(
                model: model,
                actions: actions,
                downloadActions: downloadActions,
                watcher: watcher,
                downloads: downloads,
                settings: settings
            )
            .modelContainer(container)
        )
        panel.keyHandler = { [weak self] event in self?.handleKey(event) ?? false }
        panel.shortcutHandler = { [weak self] event in self?.handleShortcut(event) ?? false }
        panel.modifiersHandler = { [weak self] flags in self?.modifiersChanged(flags) }
        panel.scrollHandler = { [weak self] event in self?.scroller.handle(event) ?? false }
        self.panel = panel
    }

    func registerStrip(_ scrollView: NSScrollView) {
        clipStrip = scrollView
        retargetScroller()
    }

    func registerDownloadStrip(_ scrollView: NSScrollView) {
        downloadStrip = scrollView
        retargetScroller()
    }

    func scrollStripToStart() {
        scroller.scrollToStart()
    }

    private func retargetScroller() {
        let target = model.tab == .downloads && settings.showsDownloads ? downloadStrip : clipStrip
        guard scroller.scrollView !== target else { return }
        scroller.reset()
        scroller.scrollView = target
    }

    // MARK: - Opening

    /// From the global shortcut or the menu bar: opens with the search field
    /// ready, or closes if already open.
    func toggleFromKeyboard() {
        if model.phase == .open {
            close()
        } else {
            open(focusSearch: true)
        }
    }

    func open(on screen: NSScreen? = nil, focusSearch: Bool = false) {
        guard let panel else { return }
        cancelPending()

        if model.phase == .open {
            if focusSearch { self.focusSearch() }
            return
        }

        let target = screen ?? NotchGeometry.screenWithPointer() ?? NSScreen.main
        let metrics = target.map(NotchMetrics.init(screen:)) ?? model.metrics
        if metrics != model.metrics || !panel.isVisible {
            // Only a hidden window is ever moved or resized.
            panel.orderOut(nil)
            model.phase = .closed
            model.metrics = metrics
            panel.setFrame(metrics.panelFrame, display: false)
        }

        panel.ignoresMouseEvents = false
        model.now = Date()
        model.openCount += 1
        if !settings.showsDownloads { model.tab = .clipboard }
        if model.tab == .downloads { model.unseenDownloads = 0 }
        retargetScroller()
        scroller.scrollToStart()
        // A folder granted access a moment ago starts filing now.
        watcher.sync()
        downloads.sync()
        downloads.refresh()

        let wasVisible = panel.isVisible
        panel.orderFrontRegardless()
        installPointerMonitors()
        pointerHasBeenInside = pointerIsOverPanel()

        // From closed, let the notch-sized shape reach the screen first, so
        // what the eye sees is the notch itself growing.
        if wasVisible {
            expand()
        } else {
            DispatchQueue.main.async { [weak self] in self?.expand() }
        }

        if focusSearch { self.focusSearch() }
    }

    private func expand() {
        guard model.phase != .open else { return }
        withAnimation(Theme.open) { model.phase = .open }
    }

    func close() {
        cancelPending()
        removePointerMonitors()
        detail.hide()
        guard model.phase == .open else { return }

        model.showsShortcutHints = false
        withAnimation(Theme.close) {
            model.phase = .closed
        } completion: { [weak self] in
            guard let self, self.model.phase == .closed else { return }
            self.panel?.orderOut(nil)
            self.model.resetTransientState()
            self.model.copiedClipID = nil
            self.model.copiedDownloadID = nil
        }
    }

    /// Flash "Copied" on the card, then close.
    func confirmCopy(of clipID: UUID?) {
        withAnimation(Theme.hover) { model.copiedClipID = clipID }
        DispatchQueue.main.asyncAfter(deadline: .now() + (clipID == nil ? 0.05 : 0.32)) { [weak self] in
            MainActor.assumeIsolated { self?.close() }
        }
    }

    /// The same, for a download's card.
    func confirmDownloadCopy(of id: String?) {
        withAnimation(Theme.hover) { model.copiedDownloadID = id }
        DispatchQueue.main.asyncAfter(deadline: .now() + (id == nil ? 0.05 : 0.32)) { [weak self] in
            MainActor.assumeIsolated { self?.close() }
        }
    }

    // MARK: - Tabs

    /// Clipboard or Downloads. Each starts fresh: no search left over from
    /// the other, nothing still picked.
    func switchTab(to tab: NotchModel.Tab) {
        guard model.tab != tab, tab == .clipboard || settings.showsDownloads else { return }
        detail.hide()
        withAnimation(Theme.select) {
            model.tab = tab
            model.query = ""
            model.selection = nil
            model.downloadCursor = nil
            model.downloadSelection.removeAll()
            model.isNamingCollection = false
            if tab == .downloads { model.unseenDownloads = 0 }
        }
        retargetScroller()
    }

    func focusSearch() {
        takeKeyboard()
        model.searchFocusRequests += 1
    }

    func takeKeyboard() {
        guard let panel, panel.isVisible else { return }
        panel.makeKey()
    }

    func openSettingsWindow() {
        close()
        showSettings()
    }

    private func cancelPending() {
        pendingOpen?.cancel()
        pendingOpen = nil
        pendingClose?.cancel()
        pendingClose = nil
        peekTimer?.cancel()
        peekTimer = nil
    }

    // MARK: - Detail

    func showDetail(for clip: Clip) {
        guard model.phase == .open, let panel else { return }
        let view = ClipDetailView(clip: clip, actions: actions) { [weak self] in self?.detail.hide() }
            .modelContainer(container)
        detail.show(view, size: ClipDetailView.size(for: clip), below: panel.frame, keyHandler: { [weak self] event in
            // Escape or Space puts the preview away, like Quick Look.
            guard event.keyCode == 53 || event.keyCode == 49 else { return false }
            self?.detail.hide()
            return true
        })
    }

    func showDownloadPreview(for item: DownloadItem) {
        guard model.phase == .open, let panel else { return }
        let view = DownloadPreviewView(item: item, actions: downloadActions) { [weak self] in self?.detail.hide() }
        detail.show(view, size: DownloadPreviewView.size, below: panel.frame, keyHandler: { [weak self] event in
            guard event.keyCode == 53 || event.keyCode == 49 else { return false }
            self?.detail.hide()
            return true
        })
    }

    func hideDetail() {
        detail.hide()
    }

    // MARK: - Deleting

    /// Hides the card at once and deletes it for good a few seconds later, so
    /// a stray click costs an Undo, not the clip. Apple's guidance is not to
    /// ask "Are you sure?" about an action people can take back — so nothing
    /// asks.
    func delete(_ clip: Clip) {
        if detail.isVisible {
            detail.hide()
            // The preview was under the pointer. With it gone the pointer is
            // outside the notch, which would close it — and its Undo — on the
            // next nudge of the mouse. Stay open until the pointer comes back.
            pointerHasBeenInside = pointerIsOverPanel()
        }
        if model.selection == clip.id { model.selection = nil }
        withAnimation(Theme.select) { model.pendingDeletions.append(clip.id) }

        // Each delete restarts the clock, so a run of them stays undoable.
        deletionTimer?.cancel()
        let work = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated { self?.finishDeletions() }
        }
        deletionTimer = work
        DispatchQueue.main.asyncAfter(deadline: .now() + Self.undoWindow, execute: work)
    }

    /// Brings back the most recent delete, in its old place.
    func undoDelete() {
        guard let last = model.pendingDeletions.last else { return }
        stopHiding(last)
    }

    /// Makes every pending delete final. Also called when the app quits.
    func finishDeletions() {
        deletionTimer?.cancel()
        deletionTimer = nil
        guard !model.pendingDeletions.isEmpty else { return }
        // Delete first, then stop hiding: the other way round, the cards
        // would flash back for a frame.
        actions.store.delete(ids: model.pendingDeletions)
        model.pendingDeletions.removeAll()
    }

    private func stopHiding(_ id: UUID) {
        withAnimation(Theme.select) { model.pendingDeletions.removeAll { $0 == id } }
        if model.pendingDeletions.isEmpty {
            deletionTimer?.cancel()
            deletionTimer = nil
        }
    }

    // MARK: - Taking downloads off the shelf

    /// The same promise as deleting a clip: the card goes at once, the real
    /// change — off the shelf, or the file to the Trash — happens a few
    /// seconds later, and until then Undo puts the card back. Waiting means
    /// Undo never has to reach into the Trash for a file.
    func removeDownloads(_ items: [DownloadItem], trashing: Bool) {
        let batch = items.filter { !model.pendingRemovals.contains($0.id) }
        guard !batch.isEmpty else { return }
        let ids = batch.map(\.id)
        if detail.isVisible {
            detail.hide()
            // As with a delete: stay open until the pointer comes back.
            pointerHasBeenInside = pointerIsOverPanel()
        }
        model.downloadSelection.subtract(ids)
        if let cursor = model.downloadCursor, ids.contains(cursor) { model.downloadCursor = nil }
        removalBatches.append((batch, trashing))
        model.removalLabel = trashing ? "Moved to Trash" : "Deleted"
        withAnimation(Theme.select) { model.pendingRemovals.append(contentsOf: ids) }

        removalTimer?.cancel()
        let work = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated { self?.finishRemovals() }
        }
        removalTimer = work
        DispatchQueue.main.asyncAfter(deadline: .now() + Self.undoWindow, execute: work)
    }

    /// Brings back everything the last removal took, in its old place.
    func undoRemoval() {
        guard let last = removalBatches.popLast() else { return }
        let ids = Set(last.items.map(\.id))
        withAnimation(Theme.select) { model.pendingRemovals.removeAll { ids.contains($0) } }
        if let previous = removalBatches.last {
            model.removalLabel = previous.trashing ? "Moved to Trash" : "Deleted"
        }
        if model.pendingRemovals.isEmpty {
            removalTimer?.cancel()
            removalTimer = nil
        }
    }

    /// Makes every pending removal real. Also called when the app quits.
    func finishRemovals() {
        removalTimer?.cancel()
        removalTimer = nil
        let batches = removalBatches
        removalBatches.removeAll()
        guard !batches.isEmpty else { return }
        // Act first, then stop hiding, so the cards never flash back.
        for batch in batches {
            downloadActions.finishRemoval(of: batch.items, trashing: batch.trashing)
        }
        model.pendingRemovals.removeAll()
    }

    // MARK: - Copy confirmation

    /// The notch widens for a moment with a glimpse of what was just copied —
    /// so a copy is confirmed where you already look, without a window
    /// appearing somewhere else on screen.
    func didCapture(_ clip: Clip) {
        // Copying again something just deleted brings that card back —
        // otherwise the pending delete would take the new copy with it.
        if model.pendingDeletions.contains(clip.id) { stopHiding(clip.id) }

        guard model.phase != .open else { return }
        // The next open shows whatever happened last.
        model.tab = .clipboard
        guard settings.showsCopyPeek else { return }
        showPeek(Peek(clip))
    }

    /// A download finished. The notch says so, and the next time it opens it
    /// opens on the Downloads tab, with the new file at the front.
    func didDownload(_ item: DownloadItem) {
        guard model.phase != .open else {
            // Open on the clipboard: a count on the Downloads tab, rather
            // than the shelf changing under the pointer.
            if model.tab != .downloads { withAnimation(Theme.select) { model.unseenDownloads += 1 } }
            return
        }
        model.tab = .downloads
        model.downloadFilter = .all
        model.unseenDownloads = 0

        guard settings.showsDownloadPeek else { return }
        // A batch finishing together reads "3 downloaded", not three flashes —
        // counted from the moment the first one is shown, not once it's on screen.
        peekDownloads = peekTimer != nil && model.peek?.download != nil ? peekDownloads + 1 : 1
        showPeek(Peek(item, count: peekDownloads))
    }

    private func showPeek(_ peek: Peek) {
        guard let panel, model.phase != .open else { return }

        if model.phase == .closed {
            let screen = NotchGeometry.screenWithPointer() ?? NSScreen.main
            let metrics = screen.map(NotchMetrics.init(screen:)) ?? model.metrics
            if metrics != model.metrics || !panel.isVisible {
                panel.orderOut(nil)
                model.metrics = metrics
                panel.setFrame(metrics.panelFrame, display: false)
            }
            model.peek = peek
            // Purely a confirmation: clicks pass straight through it.
            panel.ignoresMouseEvents = true
            panel.orderFrontRegardless()
            DispatchQueue.main.async { [weak self] in
                guard let self, self.model.phase == .closed else { return }
                withAnimation(Theme.peek) { self.model.phase = .peek }
            }
        } else {
            withAnimation(Theme.select) { model.peek = peek }
        }

        peekTimer?.cancel()
        let work = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated { self?.endPeek() }
        }
        peekTimer = work
        DispatchQueue.main.asyncAfter(deadline: .now() + Self.peekDuration, execute: work)
    }

    private func endPeek() {
        peekTimer = nil
        guard model.phase == .peek else { return }
        withAnimation(Theme.close) {
            model.phase = .closed
        } completion: { [weak self] in
            guard let self, self.model.phase == .closed else { return }
            self.panel?.orderOut(nil)
            self.model.peek = nil
            self.peekDownloads = 0
        }
    }

    // MARK: - Hover

    private func rebuildHotZones() {
        hotZones.forEach { $0.remove() }
        hotZones = NSScreen.screens.map { screen in
            let zone = HotZoneWindow(
                onEnter: { [weak self] in self?.pointerEnteredNotch(on: screen) },
                onExit: { [weak self] in self?.pointerLeftNotch() },
                onClick: { [weak self] in self?.open(on: screen) }
            )
            zone.opensOnClick = !settings.opensOnHover
            zone.place(at: NotchGeometry.hotZone(on: screen))
            return zone
        }
    }

    private func pointerEnteredNotch(on screen: NSScreen) {
        guard settings.opensOnHover, model.phase != .open else { return }
        pendingOpen?.cancel()
        let work = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated { self?.open(on: screen) }
        }
        pendingOpen = work
        DispatchQueue.main.asyncAfter(deadline: .now() + Self.hoverIntent, execute: work)
    }

    private func pointerLeftNotch() {
        pendingOpen?.cancel()
        pendingOpen = nil
    }

    private func screensChanged() {
        close()
        if model.phase == .peek {
            panel?.orderOut(nil)
            model.phase = .closed
        }
        rebuildHotZones()
    }

    // MARK: - Closing when the pointer leaves

    private func installPointerMonitors() {
        guard pointerMonitors.isEmpty else { return }

        let moved = NSEvent.addGlobalMonitorForEvents(matching: [.mouseMoved, .leftMouseDragged]) { [weak self] _ in
            MainActor.assumeIsolated { self?.pointerMoved() }
        }
        let movedInside = NSEvent.addLocalMonitorForEvents(matching: [.mouseMoved]) { [weak self] event in
            MainActor.assumeIsolated { self?.pointerMoved() }
            return event
        }
        // A click anywhere outside Cache's own windows means "done".
        let clickedAway = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown]) { [weak self] _ in
            MainActor.assumeIsolated { self?.close() }
        }
        pointerMonitors = [moved, movedInside, clickedAway].compactMap { $0 }
    }

    private func removePointerMonitors() {
        pointerMonitors.forEach(NSEvent.removeMonitor)
        pointerMonitors.removeAll()
    }

    private func pointerMoved() {
        guard model.phase == .open else { return }

        if pointerIsOverPanel() {
            pointerHasBeenInside = true
            pendingClose?.cancel()
            pendingClose = nil
            return
        }

        // Stay open while typing, mid-drag, or while naming a collection —
        // and when it was opened from the keyboard and the pointer has never
        // come near it.
        guard pointerHasBeenInside,
              NSEvent.pressedMouseButtons == 0,
              panel?.isKeyWindow != true,
              !model.isNamingCollection,
              pendingClose == nil
        else { return }

        let work = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.pendingClose = nil
                if !self.pointerIsOverPanel(), NSEvent.pressedMouseButtons == 0 { self.close() }
            }
        }
        pendingClose = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.2, execute: work)
    }

    private func pointerIsOverPanel() -> Bool {
        guard let panel else { return false }
        var region = panel.frame
        if let preview = detail.frame { region = region.union(preview) }
        return region.insetBy(dx: -6, dy: -6).contains(NSEvent.mouseLocation)
    }

    // MARK: - Keyboard

    private func handleKey(_ event: NSEvent) -> Bool {
        guard model.phase == .open else { return false }
        let modifiers = event.modifierFlags.intersection([.command, .option, .control, .shift])
        let naming = model.isNamingCollection
        let onDownloads = model.tab == .downloads

        switch event.keyCode {
        case 48: // Tab goes between the clipboard and downloads.
            guard modifiers.isEmpty || modifiers == .shift, !naming, settings.showsDownloads else { return false }
            switchTab(to: onDownloads ? .clipboard : .downloads)
            return true
        case 53: // Escape backs out one layer at a time.
            if detail.isVisible { detail.hide() }
            else if naming { model.isNamingCollection = false }
            else if onDownloads && !model.downloadSelection.isEmpty {
                withAnimation(Theme.select) { model.downloadSelection.removeAll() }
            }
            else if !model.query.isEmpty { model.query = "" }
            else { close() }
            return true
        case 36, 76: // Return, Enter
            guard modifiers.isEmpty, !naming else { return false }
            model.send(.copySelection)
            return true
        case 123, 126: // Left, Up
            guard modifiers.isEmpty, !naming else { return false }
            model.send(.move(-1))
            return true
        case 124, 125: // Right, Down
            guard modifiers.isEmpty, !naming else { return false }
            model.send(.move(1))
            return true
        case 49: // Space previews, when there is nothing typed to add a space to.
            let hasCursor = onDownloads ? model.downloadCursor != nil : model.selection != nil
            guard modifiers.isEmpty, !naming, model.query.isEmpty, hasCursor else { return false }
            model.send(.previewSelection)
            return true
        default:
            return false
        }
    }

    private func handleShortcut(_ event: NSEvent) -> Bool {
        guard model.phase == .open,
              event.modifierFlags.intersection([.command, .option, .control, .shift]) == .command
        else { return false }

        if event.keyCode == 51 { // ⌘⌫
            model.send(.deleteSelection)
            return true
        }
        switch event.charactersIgnoringModifiers?.lowercased() {
        case let key? where Int(key).map({ (1...9).contains($0) }) == true:
            model.send(.copyNumber(Int(key) ?? 1))
            return true
        case "f":
            focusSearch()
            return true
        case "c" where model.tab == .downloads && (model.downloadCursor != nil || !model.downloadSelection.isEmpty):
            model.send(.copyFiles)
            return true
        case "z" where model.tab == .downloads && !model.pendingRemovals.isEmpty:
            undoRemoval()
            return true
        case "z" where model.tab == .clipboard && !model.pendingDeletions.isEmpty:
            undoDelete()
            return true
        case ",":
            openSettingsWindow()
            return true
        default:
            return false
        }
    }

    private func modifiersChanged(_ flags: NSEvent.ModifierFlags) {
        let showHints = flags.intersection([.command, .option, .control, .shift]) == .command && model.phase == .open
        if showHints != model.showsShortcutHints {
            withAnimation(Theme.hover) { model.showsShortcutHints = showHints }
        }
    }
}
